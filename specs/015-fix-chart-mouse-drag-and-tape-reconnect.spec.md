# SPEC-015: Corrección de Arrastre de Ratón en Gráfico y Resiliencia Definitiva de Cinta tras Reconexión

- **Estado**: `IMPLEMENTADA`
- **Fecha**: 2026-11-04
- **Autor / Arquitecto**: Antigravity
- **Archivos Afectados**: `VelocityHubIndicator.cs`

---

## 1. Intención de Negocio

### Problema
1. **El HUD no se puede mover con el ratón en el gráfico**:
   En `OnInit()`, si `CurrentChart` es null al inicio de la carga de Quantower o si el gráfico cambia de ventana/plantilla, los eventos `CurrentChart.MouseDown`, `MouseMove`, `MouseUp` nunca se suscribían porque no existía un mecanismo de re-enganche en `EnsureIndicatorHealthy()`.
2. **La data de cinta queda en cero tras reconexión de red o reinicio**:
   En SPEC-014 se intentó usar `Core.Instance.GetSymbol(...)` para resolver el símbolo. En Quantower, los símbolos devueltos por `Core.Instance.GetSymbol()` son definiciones de catálogo que NO tienen la suscripción activa de cotizaciones de mercado en tiempo real del chart. La única instancia que recibe los eventos `NewLast` del broker es la instancia nativa del gráfico (`this.Symbol ?? HistoricalData?.Symbol`). Al sustituirla por un símbolo huérfano, `OnSymbolNewLast` dejaba de recibir ticks permanentemente.

---

## 2. Comportamiento Esperado (BDD)

### Escenario 1: Arrastre del HUD en el lienzo del gráfico
- **Dado** que el indicador tiene `FloatingHud = false` y está visible en el gráfico.
- **Cuando** el usuario hace clic con el botón izquierdo sobre el área del HUD (`_hudBounds`) y mueve el ratón.
- **Entonces** los eventos `MouseDown`, `MouseMove`, `MouseUp` capturan la posición y mueven el HUD en tiempo real.
- **Y** la suscripción a `CurrentChart` se garantiza continuamente mediante `EnsureChartMouseHooked()`.

### Escenario 2: Flujo ininterrumpido de cinta (`Symbol.NewLast`) tras corte de red o reinicio
- **Dado** que Quantower pierde la conexión a internet o se cierra y se vuelve a abrir.
- **Cuando** el broker se reconecta y transmite cotizaciones para el instrumento activo.
- **Entonces** `EnsureTapeHooked()` se vincula exclusivamente a `this.Symbol` (o `HistoricalData?.Symbol`), garantizando la suscripción idempotente a `NewLast`.
- **Y** `OnSymbolNewLast` encola los ticks en `_tapeTicksQueue`, calculando DELTA y VOL sin quedar en cero.

---

## 3. Plano Técnico

1. **`EnsureChartMouseHooked()`**:
   - Comprueba `CurrentChart != null`.
   - Si `_hookedChart != CurrentChart`, desengancha el anterior y suscribe `MouseDown`, `MouseMove`, `MouseUp` al actual de forma idempotente.
   - Se invoca en `EnsureIndicatorHealthy()`, `OnInit()`, `OnPaintChart()` y `OnUpdate()`.
2. **`EnsureTapeHooked()`**:
   - `Symbol activeSymbol = this.Symbol ?? HistoricalData?.Symbol;`
   - Elimina cualquier llamada a `ResolveLiveSymbol` o `Core.Instance.GetSymbol`.
   - Si `_subscribedSymbol != activeSymbol`, desuscribe el anterior y suscribe `activeSymbol.NewLast += OnSymbolNewLast`.
   - Re-enganche idempotente constante (`activeSymbol.NewLast -= OnSymbolNewLast; activeSymbol.NewLast += OnSymbolNewLast;`).
3. **`_hudBounds` y Coordenadas de Arrastre**:
   - `bounds` en `OnChartMouseMove` respeta los límites de `chartBounds` y no desborda la pantalla.

---

## 4. Criterios de Aceptación

- [x] CA-01: `validate-spec.ps1` finaliza con 0 errores y despliega la DLL.
- [ ] CA-02: El HUD sobre el gráfico responde al clic izquierdo y se puede arrastrar suavemente por la pantalla.
- [ ] CA-03: Al simular pérdida de red o reabrir Quantower, los valores de cinta (DELTA y VOL) se actualizan en tiempo real tras la reconexión.

