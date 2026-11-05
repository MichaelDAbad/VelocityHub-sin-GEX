# SPEC-012: Auto-Recuperación tras Pérdida de Conexión de Red y Persistencia del HUD Flotante

## Metadatos
- **ID**: SPEC-012
- **Título**: Auto-Recuperación tras Pérdida de Conexión de Red y Persistencia del HUD Flotante
- **Nivel SDD**: Nivel 2 (Feature / Arquitectura)
- **Fecha**: 2026-11-03
- **Estado**: Aprobado / En Implementación
- **Autor**: Antigravity (Advanced Agentic Coding)

---

## 1. Contexto y Problema

Cuando el entorno de ejecución pierde la conexión a internet (caída de red, microcorte, desconexión del broker o cambio de adaptador) y posteriormente se restablece:
1. **La ventana flotante (`FloatingHudForm`) desaparece de la pantalla**:
   Quantower recarga los datos históricos del gráfico y llama a `OnClear()` en los indicadores adjuntos. `VelocityHubIndicator.cs` ejecutaba en `OnClear()` la destrucción destructiva e incondicional del formulario flotante (`StopFloatingHud()`, `FloatingHudForm.CloseAllFormsForIndicator(this)`), del timer de opciones (`_optionsPollTimer.Dispose()`), del cliente COM (`_rtdClient?.Dispose()`) y desenganchaba `Symbol.NewLast`. Dado que Quantower **no vuelve a llamar a `OnInit()`** tras una recarga por reconexión, todos los recursos quedaban destruidos indefinidamente.
2. **Telemetría de opciones y cinta congeladas**:
   El evento de cinta quedaba desconectado y el timer de polling destruido. Adicionalmente, el servidor COM local de ThinkOrSwim (`tos.exe`) sigue corriendo en segundo plano respondiendo `Heartbeat() == 1`, pero su streaming interno hacia Schwab se interrumpe y no reactiva las cotizaciones de los tópicos existentes hasta que se fuerce una reconexión de la sesión COM.

---

## 2. Solución Arquitectónica

La solución se estructura en cuatro componentes complementarios:

### 2.1 Desacoplamiento de Ciclo de Vida: `OnClear()` vs `Dispose()`
- **`OnClear()`**: Su responsabilidad se restringe a limpiar buffers y colas de cálculo de datos (`_tapeTicksQueue.Clear()`, `_optionsSnapshotsQueue.Clear()`) bajo `lock (_dataLock)` y resetear estados de calibración transitorios. **No debe** destruir la ventana flotante, ni el timer de opciones, ni el cliente RTD. Al finalizar, invoca `EnsureIndicatorHealthy()`.
- **`Dispose()`**: Es el punto oficial de ciclo de vida donde Quantower notifica la eliminación definitiva del indicador del gráfico. Aquí se ejecutan:
  - `StopFloatingHud()` y `FloatingHudForm.CloseAllFormsForIndicator(this)`.
  - Desuscripción de eventos de mouse del gráfico (`CurrentChart.MouseDown`, `MouseMove`, `MouseUp`).
  - Desuscripción de cinta (`Symbol.NewLast -= OnSymbolNewLast`).
  - Detención y liberación del timer `_optionsPollTimer`.
  - Liberación del cliente RTD `_rtdClient?.Dispose()`.
  - Llamada a `base.Dispose()`.

### 2.2 Motor de Auto-Sanación (`EnsureIndicatorHealthy`) y Resolución de Símbolo Activo (`GetActiveSymbol`)
Se incorpora un método de guardia de bajo costo computacional:
- **Resolución Multi-Fuente de Símbolo (`GetActiveSymbol`)**: Obtiene la instancia activa desde `Symbol ?? CurrentChart?.Symbol ?? HistoricalData?.Symbol`, persistiendo el último nombre válido conocido en `_lastKnownSymbolName` para evitar que el HUD muestre un prefijo vacío (`→ SPX`) durante transiciones de red.
- **Enganche por Referencia de Símbolo (`_subscribedSymbol`)**:
  - En lugar de un flag estático booleano, mantiene `_subscribedSymbol`. Si Quantower reemplaza la instancia de `Symbol` en memoria tras reconectar el feed del broker (`!ReferenceEquals(_subscribedSymbol, activeSymbol)`), desuscribe la instancia anterior y suscribe la nueva atómicamente a `NewLast`.
  - En `OnClear()`, se invalida explícitamente `_subscribedSymbol = null;` para obligar a que el siguiente ciclo de repintado o actualización reenganche una suscripción limpia y fresca al evento `NewLast`.
- Verifica si `ShowOptionsRow == true` y `_optionsPollTimer == null`: reconstruye el timer de `500ms`, reconecta los eventos y arranca.
- Verifica si `FloatingHud == true`: si la ventana no existe, fue cerrada o fue dispuesta (`_floatingForm == null || _floatingForm.IsDisposed || FloatingHudForm.Current == null || FloatingHudForm.Current.IsDisposed`), arranca `StartFloatingHud()`. Si la ventana existe y sigue viva, asegura la referencia refrescando `FloatingHudForm.Current.SetIndicator(this)`.
- Se invoca periódicamente desde `OnPaintChart`, `OnUpdate(UpdateArgs args)`, `OnClear()` y en el ciclo del timer de actualización de `FloatingHudForm`.

### 2.3 Watchdog de Inactividad de Flujo de Datos en `TosRtdClient.cs`
- En `ComThreadLoop()`, si el cliente está conectado (`_isConnected && _rtdServer != null`), existen tópicos activos registrados (`_topicsById.Count > 0`), y han transcurrido más de `30 segundos` sin recibir una sola actualización en `RefreshRtdTopics()` (`_lastDataReceivedUtc != DateTime.MinValue`), se invoca `HandleDisconnect("Data stalled for > 30s (Internet reconnect recovery)")`.
- Esto provoca la terminación limpia de la sesión COM anterior y la reconexión automática en el siguiente ciclo, re-encolando todas las suscripciones activas (`RequeueAllActiveSubscriptions()`).

---

## 3. Escenarios BDD (Behavior-Driven Development)

### Escenario 1: Recarga de datos por reconexión sin pérdida de HUD flotante
- **Given** que el indicador `VelocityHub` está activo con `FloatingHud = true` y una ventana flotante visible en el escritorio.
- **When** se produce una desconexión de red y Quantower invoca `OnClear()` para recargar las barras del gráfico.
- **Then** la ventana flotante `FloatingHudForm` NO se cierra ni desaparece.
- **And** las colas de datos de cinta y opciones se limpian de forma segura bajo `lock (_dataLock)`.
- **And** el indicador se auto-sana inmediatamente a través de `EnsureIndicatorHealthy()`.

### Escenario 2: Reanudación automática del flujo de cinta (`Symbol.NewLast`)
- **Given** que la conexión de red se restablece y el instrumento subyacente vuelve a emitir ticks.
- **When** se llama a `OnPaintChart` o `OnUpdate`.
- **Then** `EnsureIndicatorHealthy()` confirma que `Symbol.NewLast` está enganchado.
- **And** las métricas de cinta (DELTA, VOL) se calculan y renderizan en tiempo real sin requerir interacción manual del usuario.

### Escenario 3: Recuperación de tópicos RTD estancados
- **Given** que ThinkOrSwim pierde la conexión a Schwab y la restablece, pero los tópicos COM quedan mudos.
- **When** transcurren más de 30 segundos sin que `RefreshData` reciba paquetes (`DateTime.UtcNow - _lastDataReceivedUtc > 30s`).
- **Then** el watchdog de `TosRtdClient.cs` ejecuta `HandleDisconnect()`.
- **And** el hilo COM reconecta el servidor `Tos.RTD` y re-encola todas las suscripciones activas mediante `RequeueAllActiveSubscriptions()`.
- **And** la telemetría de opciones (KINETIC, GEX, DEX, VANNA) vuelve a fluir normalmente.

### Escenario 4: Limpieza absoluta al remover el indicador del gráfico
- **Given** que el usuario decide remover el indicador del gráfico de Quantower.
- **When** Quantower llama a `Dispose()`.
- **Then** la ventana flotante se cierra forzosamente (`StopFloatingHud()`).
- **And** el timer de opciones se destruye (`_optionsPollTimer.Dispose()`).
- **And** el cliente COM libera sus referencias (`_rtdClient?.Dispose()`).
- **And** no quedan hilos ni formularios zombis en memoria.

---

## 4. Invariantes Arquitectónicas
1. **Concurrencia**: Todo vaciado de colas en `OnClear()` debe ocurrir bajo `lock (_dataLock)`.
2. **Aislamiento STA**: La reactivación o refresco de `FloatingHudForm` debe preservar el apartamento STA y la sincronización con `s_FloatingHudGlobalLock`.
3. **Validación Automática**: El script `.\scripts\validate-spec.ps1` debe pasar al 100% (cero fallas de guardrails y compilación exitosa).

