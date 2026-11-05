# SPEC-009: Reactividad Dinámica y Resiliencia al Cambiar de Símbolo Subyacente

- **Estado**: `IMPLEMENTADA Y VERIFICADA`
- **Fecha**: 2026-11-02
- **Autor / Arquitecto**: Antigravity & Lead Quantitative Architect
- **Archivos Afectados**:
  - [`VelocityHubIndicator.cs`](VelocityHubIndicator.cs)
  - [`TosRtdClient.cs`](TosRtdClient.cs)
  - [`specs/SYSTEM_SPEC.md`](specs/SYSTEM_SPEC.md)

---

## 1. Intención de Negocio (Agile / Propósito)

### Problema o Necesidad
Al cambiar el símbolo subyacente en caliente en la configuración del indicador (`GexUnderlying`), o al cambiar el instrumento del gráfico en Quantower, el flujo de opciones se congela o se pierde la conexión con ThinkOrSwim:
1. **Falta de reactividad en caliente**: `_instrumentPreset` y `_rtdUnderlyingSymbol` se inicializaban únicamente en `OnInit()`. Si el usuario cambia `GexUnderlying` en la ventana de ajustes, Quantower no vuelve a invocar `OnInit()`, por lo que el indicador seguía consultando el subyacente anterior y nunca suscribía los 31 strikes del nuevo instrumento.
2. **Desincronización en `OnClear()`**: `_rtdClient` no se anulaba (`_rtdClient = null`), `_isChainSubscribed` no se reseteaba a `false`, y `_currentAtmStrike` retenía el valor viejo.
3. **Falso positivo de desconexión en `SubscribeTopicInternal`**: Si un strike individual de un nuevo subyacente no tenía cotización o devolvía una cadena informativa con "disconnected", `TosRtdClient` erróneamente destruía la conexión COM global de ThinkOrSwim ejecutando `HandleDisconnect()`.

### Historia de Usuario
> **Como** trader institucional que cambia activamente entre instrumentos (ej. `MES/SPY`, `MNQ/QQQ`, `SPX`, `NDX`),  
> **quiero** que al cambiar el símbolo subyacente en la configuración o el gráfico el indicador detecte el cambio en caliente, desuscriba los strikes anteriores, suscriba de inmediato el nuevo subyacente y preserve la conexión RTD viva y continua,  
> **para** disponer de telemetría de opciones 0DTE inmediata sin caídas de conexión ni necesidad de reiniciar Quantower.

---

## 2. Comportamiento Esperado (BDD - Escenarios de Negocio)

### Escenario 1: Cambio de subyacente en la configuración en caliente
- **Dado** que `VelocityHub-vX` está corriendo con `SPX` suscrito,
- **Cuando** el usuario cambia `GexUnderlying` a `QQQ` en la configuración del indicador,
- **Entonces** en la siguiente iteración de muestreo (`500ms`), `OnOptionsPollTimerElapsed` detecta `GexUnderlying != _lastGexUnderlying`, desuscribe los strikes antiguos de `SPX`, resuelve el nuevo preset `QQQ`, suscribe `LAST`, `MARK` y `CLOSE` de `QQQ`, resetea `_isChainSubscribed = false` y `_currentAtmStrike = 0.0`, suscribe los 31 strikes de `QQQ` en cuanto recibe el precio spot y actualiza el footer sin interrumpir la conexión COM global.

### Escenario 2: Cambio de símbolo en el gráfico Quantower (`OnClear` -> `OnInit`)
- **Dado** que el usuario cambia la pestaña del gráfico de `MES` a `MNQ`,
- **Cuando** Quantower ejecuta `OnClear()` y posteriormente `OnInit()`,
- **Entonces** `OnClear()` anula la referencia `_rtdClient = null`, resetea `_isChainSubscribed = false`, `_currentAtmStrike = 0.0`, `_lastGexUnderlying = null` y limpia las colas; al ejecutarse `OnInit()`, se crea una instancia fresca de `TosRtdClient`, se conecta al motor compartido del `AppDomain` sin esperar retardos y suscribe el nuevo subyacente de forma inmediata.

### Escenario 3: Tópico individual sin cotización o inválido
- **Dado** que se suscribe un strike atípico o sin liquidez,
- **Cuando** `ConnectData` falla o devuelve un código de error COM específico para ese tópico,
- **Entonces** `TosRtdClient` registra el error en `_lastErrorMessage` para ese tópico pero **NO destruye la conexión COM global** a menos que ocurra un error fatal de transporte RPC (`0x800706BA` / `0x80010108`).

---

## 3. Plano Técnico (SDD - Contrato para la IA)

### 3.1 Componentes y Modificaciones
1. **[`VelocityHubIndicator.cs`](VelocityHubIndicator.cs)**:
   - Agregar campo `private string _lastGexUnderlying;`.
   - En `OnOptionsPollTimerElapsed`:
     - Detectar `bool underlyingChanged = _lastGexUnderlying != null && !string.Equals(GexUnderlying, _lastGexUnderlying, StringComparison.OrdinalIgnoreCase);`.
     - Si `underlyingChanged || _instrumentPreset == null`:
       - Desuscribir el prefijo del subyacente anterior con `_rtdClient?.UnsubscribePrefix(_instrumentPreset.GetOptionUnsubscribePrefix());`.
       - Limpiar estado: `_currentAtmStrike = 0.0; _isChainSubscribed = false; _subscribedStrikePairs.Clear(); lock (_dataLock) { _optionsSnapshotsQueue.Clear(); }`.
       - Actualizar `_lastGexUnderlying = GexUnderlying; _instrumentPreset = InstrumentPreset.GetByName(GexUnderlying); _rtdUnderlyingSymbol = _instrumentPreset?.GetRtdUnderlying() ?? GexUnderlying;`.
       - Suscribir `LAST`, `MARK` y `CLOSE` de `_rtdUnderlyingSymbol`.
   - En `OnClear()`:
     - Preservar `_rtdClient?.Dispose();`.
     - Añadir reseteo: `_rtdClient = null; _isChainSubscribed = false; _currentAtmStrike = 0.0; _lastGexUnderlying = null; _subscribedStrikePairs.Clear();`.
2. **[`TosRtdClient.cs`](TosRtdClient.cs)**:
   - En `SubscribeTopicInternal`: Aislar los errores de tópicos individuales. Reemplazar la condición amplia que contenía `connectError.IndexOf("disconnected")` por comprobación estricta de caídas reales de RPC de Windows (`0x800706BA`, `0x80010108`, `RPC server unavailable`).

### 3.2 Invariantes y Guardrails
- [x] **Cero dependencias externas**: Sin paquetes NuGet.
- [x] **Sincronización multihilo**: `lock (_dataLock)` intacto en todas las colas.
- [x] **Invariante de fórmulas cuantitativas**: Preservadas 100% intactas `KINETIC`, `GEX`, `DEX`, `VANNA`, `EMA (0.1/0.9)`, filtro `< 20000000.0`, Spike `1.15x`, histéresis ATM `0.75 / 0.65`, ventana 31 strikes `-15..15`.
- [x] **Ciclo de vida `OnClear`**: Se preserva `_rtdClient?.Dispose()` para satisfacer el validador estático.

---

## 4. Criterios de Aceptación y Validación (TDD / Verificación)

- [x] CA-01: `powershell -ExecutionPolicy Bypass -File .\scripts\validate-spec.ps1` termina con código 0.
- [x] CA-02: El binario `VelocityHub-vX.dll` se compila y se despliega limpiamente en Quantower.
- [x] CA-03: Al modificar `GexUnderlying` en caliente en la configuración, el indicador suscribe de inmediato el nuevo subyacente y limpia la cadena anterior.
- [x] CA-04: Al cambiar el símbolo del gráfico, `OnClear()` reinicia el estado de opciones y no mata la conexión por tareas retardadas.
- [x] CA-05: Un fallo en un strike individual no desconecta el servidor global de ThinkOrSwim.
