# SPEC-023: Eliminación de métricas GEX y VOL 5m y migración a layout simétrico 3×2

- **Estado**: `IMPLEMENTADA`
- **Fecha**: 2026-11-25
- **Autor / Arquitecto**: Antigravity
- **Archivos Afectados**: `VelocityHubIndicator.cs`, `specs/SYSTEM_SPEC.md`

---

## 1. Intención de Negocio (Agile / Propósito)

### Problema o Necesidad
En el indicador `VelocityHubSG` (`VelocityHub-sin-GEX`), se requiere simplificar la telemetría eliminando la métrica de opciones GEX (Gamma Exposure) y la métrica de cinta acumulada VOL 5m:
1. **GEX**: Se prescinde del monitoreo de Gamma, manteniendo el enfoque en KINETIC, DEX y VANNA. La confluencia direccional debe validarse exclusivamente con esas 3 métricas. Se elimina además la suscripción COM de `"GAMMA"`, reduciendo la carga de red y tópicos RTD.
2. **VOL 5m**: Se prescinde de la columna de volumen promedio/acumulado en minutos, reduciendo la ventana requerida de retención de cinta en memoria (`GetTapeRetentionSeconds`) a solo el máximo entre V1, V2 y Delta.
3. **Layout Simétrico 3×2**: Ambas filas del HUD pasan a tener exactamente 3 columnas (`colWidth = hudWidth / 3f`), aumentando el ancho de celda y mejorando sustancialmente la legibilidad visual en pantallas de alta resolución.

### Historia de Usuario
> **Como** trader institucional que opera cinta y opciones con `VelocityHubSG`,  
> **quiero** un panel HUD simétrico de 3 columnas (DELTA, VOL V1, VOL V2 en fila 1; KINETIC, DEX, VANNA en fila 2) con confluencia validada sobre 3 métricas,  
> **para** optimizar el espacio visual, reducir latencia COM RTD y focalizar la toma de decisiones en el flujo de velocidad y Delta/Vanna.

---

## 2. Comportamiento Esperado (BDD - Escenarios de Negocio)

### Escenario 1: Confluencia direccional de opciones sobre 3 métricas
- **Dado (Given)** que se reciben cotizaciones activas de opciones para KINETIC, DEX y VANNA,
- **Cuando (When)** se evalúa `EvaluateOptionsConfluenceWithHysteresis`,
- **Entonces (Then)** la confluencia alcista exige que `KineticRatio`, `DexRatio` y `VannaRatio` alcancen el umbral de entrada (`ConfluenceThreshold / 100`).
- **Y (And)** la confluencia bajista exige que los 3 ratios caigan por debajo de `1 - (ConfluenceThreshold / 100)`.
- **Y (And)** la retención por histéresis evalúa exclusivamente las 3 métricas contra `ConfluenceRetentionThreshold`.

### Escenario 2: Renderizado HUD 3×2
- **Dado (Given)** el renderizado del HUD en gráfico o ventana flotante,
- **Cuando (When)** se ejecuta `RenderHud`,
- **Entonces (Then)** calcula `colWidth = hudWidth / 3f` y dibuja 2 líneas separadoras verticales.
- **Y (And)** en la Fila 1 renderiza únicamente DELTA, VOL V1 y VOL V2.
- **Y (And)** en la Fila 2 renderiza únicamente KINETIC, DEX y VANNA con sus respectivos ratios porcentuales.

### Escenario 3: Retención de cinta optimizada
- **Dado (Given)** la llegada de ticks de cinta en `OnSymbolNewLast` y la evaluación de alertas en `EvaluateAlertsFromTimer`,
- **Cuando (When)** se calcula el horizonte de purga de ticks,
- **Entonces (Then)** `GetTapeRetentionSeconds()` considera únicamente `Math.Max(Math.Max(HudVelocityInterval, HudVelocityInterval2), HudDeltaInterval)`, sin retener 5 minutos de ticks innecesarios.

---

## 3. Plano Técnico (SDD - Contrato para la IA)

### 3.1 Parámetros Removidos
- `HudAvgVolMinutes` (`SortIndex = 23`).
- `AvgVolColor` (`SortIndex = 138`).
- `GexIntervalSeconds` (`SortIndex = 52`).

### 3.2 Modelos y Cómputo
- `OptionsMetricSnapshot`: se eliminan los campos `GexCall`, `GexPut`, `GexEma`.
- `OnOptionsPollTimerElapsedCore`:
  - `quoteTypes`: `{"VOLUME", "BID", "ASK", "LAST", "DELTA"}` (suprime `"GAMMA"`).
  - Eliminados `callGamma`, `putGamma`, `effectiveCallGamma`, `effectivePutGamma`, `gexCallSum`, `gexPutSum` y `gexTotal`.
- Firmas actualizadas:
  - `EvaluateOptionsConfluenceWithHysteresis(float kineticRatio, float dexRatio, float vannaRatio, bool hasOptionsData)`
  - `CheckAlerts(double vol1Sum, double vol2Sum, double deltaSum, float kineticRatio, float dexRatio, float vannaRatio, bool hasOptionsData, DateTime utcNow)`

---

## 4. Criterios de Aceptación y Validación (TDD / Verificación)

- [ ] CA-01: El proyecto compila sin errores con `colWidth = hudWidth / 3f` y sin referencias a GEX ni VOL 5m.
- [ ] CA-02: `.\scripts\validate-spec.ps1` finaliza con código de salida 0 (0 errores de validación).
- [ ] CA-03: `VelocityHubSG.dll` desplegada correctamente a `C:\AMP Quantower\Settings\Scripts\Indicators\`.
