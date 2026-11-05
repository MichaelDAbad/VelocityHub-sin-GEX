# SPEC-013: Corrección del StackOverflow por recursión en desconexión RTD

- **Estado**: `IMPLEMENTADA`
- **Fecha**: 2026-11-04
- **Autor / Arquitecto**: Antigravity
- **Archivos Afectados**: `TosRtdClient.cs`, `RtdUpdateSink.cs`, `VelocityHubIndicator.cs`, `FloatingHudForm.cs`

---

## 1. Intención de Negocio

### Problema
Desde SPEC-007/012 (2026-11-02/03), `RtdUpdateSink.Disconnect()` invoca `OnDisconnectAction` → `HandleDisconnect`. `HandleDisconnect` llama a `CleanUpServerObject` → `ServerTerminate()`, que en el servidor in-proc `Tos.RTD` (`RTDService.dll`) dispara de nuevo `sink.Disconnect()`. La guarda de `HandleDisconnect` (`!_isConnected && _rtdServer == null`) no cortaba el ciclo porque `_rtdServer` se anulaba tras `ServerTerminate`. Resultado: `StackOverflow` (`0xc00000fd`) que cierra `Starter.exe` de Quantower.

### Historia de Usuario
> **Como** trader, **quiero** que el indicador nunca derribe Quantower aunque ThinkOrSwim esté cerrado o se desconecte, **para** operar con estabilidad.

## 2. Escenarios BDD

### Escenario 1: Callback Disconnect durante ServerTerminate
- **Dado** un cliente conectado, **cuando** TOS invoca `Disconnect()` dentro de `ServerTerminate`, **entonces** la limpieza se ejecuta una sola vez, sin reentrada, y se solicita reconexión en el hilo COM.

### Escenario 2: TOS cerrado
- **Dado** que TOS no corre, **cuando** el hilo COM reintenta conectar cada 2 s, **entonces** no hay crash y el HUD muestra "Reconnecting".

### Escenario 3: Múltiples invocaciones de salud
- **Dado** llamadas concurrentes a `EnsureIndicatorHealthy` (`OnPaintChart`, `OnUpdate`, timer flotante), **entonces** se crea un solo timer y un solo cliente, y ninguna excepción se propaga a Quantower.

## 3. Plano Técnico

- `TosRtdClient`: `_disconnecting` con `Interlocked`; `CleanUpServerObject` copia y anula `_rtdServer`, `_isConnected = false` y desengancha `OnDisconnectAction` antes de `ServerTerminate`; `OnSinkDisconnected` solo marca `_reconnectRequested`; `ComThreadLoop` ejecuta `HandleDisconnect`. `_crossAppLock` inicializado estáticamente. `Start()` tolera diccionario compartido incompatible.
- `RtdUpdateSink`: `Disconnect()` idempotente.
- `VelocityHubIndicator`: `EnsureIndicatorHealthy` con `lock` + `try/catch`; creación única del timer.
- `FloatingHudForm`: el timer de 50 ms ya no llama a `EnsureIndicatorHealthy` en cada tick (solo cada ~2 s) ni a `SetIndicator` repetido.

### Invariantes
- [x] Cero NuGet.
- [x] `lock (_dataLock)` en colas.
- [x] STA y `BeginInvoke` en HUD flotante.
- [x] Motor COM compartido `TOS_RTD_ENGINE_DICT` y único hilo STA.

## 4. Criterios de Aceptación
- [ ] CA-01: `validate-spec.ps1` sin errores.
- [ ] CA-02: DLL desplegado en `C:\AMP Quantower\Settings\Scripts\Indicators`.
- [ ] CA-03: con TOS cerrado, Quantower no se cae en más de 3 min.
- [ ] CA-04: sin nuevos `0xc00000fd` en el Visor de eventos.

