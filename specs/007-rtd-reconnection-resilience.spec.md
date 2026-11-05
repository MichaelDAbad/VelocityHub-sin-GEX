# SPEC-007: Resiliencia y Auto-Reconexión Continua en Motor COM TOS RTD

- **Estado**: `VERIFICADA`
- **Fecha**: 2026-11-02
- **Autor / Arquitecto**: Antigravity & Lead Quantitative Architect
- **Archivos Afectados**:
  - [`RtdUpdateSink.cs`](RtdUpdateSink.cs)
  - [`TosRtdClient.cs`](TosRtdClient.cs)
  - [`VelocityHubIndicator.cs`](VelocityHubIndicator.cs)
  - [`specs/SYSTEM_SPEC.md`](specs/SYSTEM_SPEC.md)

---

## 1. Intención de Negocio (Agile / Propósito)

### Problema o Necesidad
En `VelocityHub-vX`, la conexión con el servidor COM de ThinkOrSwim (`Tos.RTD`) es frágil y de un solo disparo:
1. Si ThinkOrSwim no está abierto al inicializar el indicador, el hilo STA finaliza inmediatamente (`return;`) y nunca vuelve a reintentar la conexión.
2. Si ThinkOrSwim se reinicia, se congela o pierde el canal interproceso RPC (`0x800706BA` / `0x80010108`), las excepciones son silenciadas sin liberar el objeto COM zombi ni poner el cliente en estado de reconexión.
3. El callback COM `IRTDUpdateEvent.Disconnect()` está vacío, ignorando las notificaciones directas de desconexión emitidas por ThinkOrSwim.
4. No existe verificación activa de `Heartbeat` ni rutina de re-suscripción automática de tópicos (`refCount > 0`) tras una reconexión exitosa.

Este problema ya fue resuelto con éxito en el proyecto hermano [`GEXLevels-vX`](../GEXLevels-vX) (commit `74c519a`). Se requiere portar integralmente esta arquitectura de resiliencia a `VelocityHub-vX` sin alterar ninguna fórmula cuantitativa (`KINETIC`, `GEX`, `DEX`, `VANNA`, `EMA`), rendimiento de cinta (`Symbol.NewLast`) ni el contrato SDD.

### Historia de Usuario
> **Como** trader institucional que utiliza `VelocityHub-vX` en Quantower,  
> **quiero** que el motor COM RTD detecte caídas de ThinkOrSwim, libere recursos y se reconecte automáticamente en segundo plano re-suscribiendo los 31 strikes y el subyacente,  
> **para** no tener que reiniciar manualmente el indicador ni la plataforma cada vez que ThinkOrSwim se desconecta o se abre después de Quantower.

---

## 2. Comportamiento Esperado (BDD - Escenarios de Negocio)

### Escenario 1: ThinkOrSwim se inicia después de Quantower
- **Dado** que Quantower inicia `VelocityHub-vX` mientras el proceso ThinkOrSwim (`Tos.RTD`) aún no está en ejecución,
- **Cuando** transcurre el ciclo de vida del indicador y el usuario posteriormente inicia ThinkOrSwim,
- **Entonces** el hilo STA `ComThreadLoop` reintenta la conexión cada 2 segundos sin morir ni bloquear la UI; en cuanto ThinkOrSwim expone su clase COM, se conecta (`ServerStart = 1`), re-encola todas las suscripciones activas y la Fila 2 del HUD comienza a recibir opciones 0DTE normalmente.

### Escenario 2: ThinkOrSwim se reinicia o cae durante la sesión de trading
- **Dado** que `VelocityHub-vX` está recibiendo datos de opciones en tiempo real con 31 strikes suscritos,
- **Cuando** ThinkOrSwim finaliza su proceso, se congela o lanza un fallo RPC COM (`0x800706BA`),
- **Entonces** `TosRtdClient` detecta el fallo (vía excepción RPC, 3 errores consecutivos, fallo de `Heartbeat` o callback de desconexión del Sink), marca `_connected = false`, ejecuta `CleanUpServerObject()` (`ServerTerminate` y `Marshal.ReleaseComObject`) e inicia el bucle de reconexión cada 2 segundos; cuando TOS vuelve a operar, `RequeueAllActiveSubscriptions()` suscribe automáticamente todos los strikes sin intervención del usuario.

### Escenario 3: Heartbeat periódico y detección proactiva de COM zombi
- **Dado** que el indicador está conectado a TOS,
- **Cuando** transcurren 3 segundos de inactividad o sondeo,
- **Entonces** se ejecuta `_server.Heartbeat()`; si devuelve un valor menor o igual a cero o lanza una excepción COM/RPC, se dispara `HandleDisconnect()` de inmediato.

---

## 3. Plano Técnico (SDD - Contrato para la IA)

### 3.1 Componentes y Estructuras de Datos
1. **[`RtdUpdateSink.cs`](RtdUpdateSink.cs)**:
   - Preservar `_heartbeatInterval = 200` (exigido por `validate-spec.ps1`).
   - Agregar delegado `public Action OnDisconnectAction;`.
   - En `Disconnect()`, invocar con seguridad `OnDisconnectAction?.Invoke()`.
2. **[`TosRtdClient.cs`](TosRtdClient.cs)**:
   - Mantener el nombre del método del hilo como `ComThreadLoop` (exigido por `validate-spec.ps1`).
   - Implementar bucle de reconexión continuo: `while (_running) { if (!_connected || _server == null) { if (!TryConnectServer()) { Thread.Sleep(2000); continue; } } ... }`.
   - Implementar `TryConnectServer()`, `CleanUpServerObject()`, `HandleDisconnect(string reason)` y `CheckHeartbeat()`.
   - Implementar `RequeueAllActiveSubscriptions()` para re-encolar todas las suscripciones activas en `_refCounts` hacia `_pendingSubs`.
   - Detección de fallos RPC/COM (`COMException`, `0x800706BA`, `0x80010108` o 3 errores consecutivos) en `DoRefresh()` y `DoSubscribeKey()`.
   - Manejo de hilos muertos en `AppDomain`: validar `engineThread.IsAlive`; si murió, limpiar `TOS_RTD_ENGINE_DICT` y crear motor nuevo.
   - Telemetría: exponer `LastDataReceivedUtc`, `SecondsSinceLastData` y `TopicCount` dinámico.
3. **[`VelocityHubIndicator.cs`](VelocityHubIndicator.cs)**:
   - Agregar método auxiliar de verificación `EnsureRtdClient()` llamado en `OnOptionsPollTimerElapsed` para asegurar que el cliente RTD se mantenga iniciado.
   - Preservar el 100% de las fórmulas matemáticas: `KINETIC`, `GEX`, `DEX`, `VANNA`, `EMA (0.1 / 0.9)`, filtro anti-outliers `< 20000000.0`, umbral spike `1.15x`, histéresis ATM `0.75 / 0.65`, ventana de 31 strikes `-15..15`.

### 3.2 Límites Arquitectónicos e Invariantes
- [x] **Cero dependencias externas**: Sin paquetes NuGet en `VelocityHubIndicator.csproj`.
- [x] **Sincronización multihilo**: `lock (_dataLock)` intacto en todas las colas de ticks y snapshots.
- [x] **Seguridad STA y Cross-Thread**: Hilo `ApartmentState.STA` para el motor COM y para `FloatingHudForm`.
- [x] **Seguridad GDI+ y ciclo de vida en `OnClear`**: `using` en recursos gráficos y `Dispose()` completo.
- [x] **Nomenclatura limpia**: Mantener `ComThreadLoop` y `_heartbeatInterval` para satisfacer los guardrails de `validate-spec.ps1`.

---

## 4. Criterios de Aceptación y Validación (TDD / Verificación)

- [x] CA-01: `powershell -ExecutionPolicy Bypass -File .\scripts\validate-spec.ps1` termina con código de salida 0 (0 errores).
- [x] CA-02: El binario `VelocityHub-vX.dll` se compila y se despliega limpiamente en `C:\AMP Quantower\Settings\Scripts\Indicators\VelocityHub-vX.dll`.
- [x] CA-03: `RtdUpdateSink.cs` despacha `OnDisconnectAction` a `HandleDisconnect`.
- [x] CA-04: `TosRtdClient.cs` no finaliza su hilo STA si TOS no está disponible; reintenta cada 2 segundos y re-suscribe automáticamente al reconectar.
- [x] CA-05: Se preservan intactas todas las fórmulas cuantitativas, deltas y renderizado del HUD.
