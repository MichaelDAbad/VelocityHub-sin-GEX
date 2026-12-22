# SPEC-024: Matriz de Confluencia Multiactivo (Cross-Asset 0DTE Matrix)

- **Estado**: `IMPLEMENTADA`
- **Fecha**: 2026-11-26
- **Autor / Arquitecto**: Antigravity
- **Archivos Afectados**: `VelocityHubIndicator.cs`, `FloatingHudForm.cs`, `specs/SYSTEM_SPEC.md`

---

## 1. Intención de Negocio (Agile / Propósito)

### Problema o Necesidad
`VelocityHubSG` monitorea un único subyacente 0DTE. Se requiere evaluar el flujo `KINETIC` / `DEX` / `VANNA` de varios activos adyacentes (ej. `SPX`, `QQQ`, `SPY`) simultáneamente para filtrar falsos rompimientos mediante confluencia cruzada, mostrando cada activo en una fila dinámica del HUD y una barra de progreso de confluencia general.

### Historia de Usuario
> **Como** trader que opera la cinta del gráfico con confirmación de opciones,
> **quiero** una matriz con una fila por activo configurado (solo porcentaje coloreado) y una barra de % de confluencia general en el pie del HUD,
> **para** ver de un vistazo si el flujo institucional de todos los activos apunta en la misma dirección.

---

## 2. Comportamiento Esperado (BDD)

### Escenario 1: Filas dinámicas por activo configurado
- **Dado** que existen hasta 4 slots de activo (`GexUnderlying`, `GexUnderlying2`, `GexUnderlying3`, `GexUnderlying4`),
- **Cuando** un slot tiene texto (se ignoran vacíos y duplicados, sin distinguir mayúsculas),
- **Entonces** el HUD añade una fila para ese activo, suscribe su cadena `ATM ± 15` y el alto del HUD crece; si el slot se vacía, la fila desaparece y se cancelan sus suscripciones RTD.
- **Y** si todos los slots están vacíos se usa `SPX`.

### Escenario 2: Matriz de porcentajes coloreados
- **Dado** la fila de un activo con datos,
- **Cuando** se renderiza `KINETIC`, `DEX` y `VANNA`,
- **Entonces** cada celda muestra solo el porcentaje del bando dominante: `AskColor` si domina Call, `BidColor` si domina Put, `DarkGray` si es 50 %; `--` en `DarkGray` si no hay flujo o datos; se añade `⚡` si el flujo supera `1.15×` su EMA.

### Escenario 3: Confluencia direccional multiactivo
- **Dado** los ratios Call de las 3 métricas de cada activo con datos,
- **Cuando** se evalúa `EvaluateOptionsConfluenceWithHysteresis`,
- **Entonces** la confluencia alcista/bajista exige que **todos** los ratios (N activos × 3) alcancen el umbral de entrada y se retiene con la banda de retención; la alerta sonora usa el mismo criterio.

### Escenario 4: Barra de % de confluencia general
- **Dado** las métricas con flujo de todos los activos,
- **Cuando** se renderiza el pie izquierdo,
- **Entonces** el bando dominante es CALLS si el promedio de `callRatio` es `>= 0.5` (si no PUTS) y el porcentaje es el promedio de la participación del bando dominante (`callRatio` o `1 - callRatio`), pintado como barra de progreso `0..100 %` con texto `{pct}% CALLS|PUTS` (o `⚡ CONFLUENCIA ALCISTA|BAJISTA ⚡` durante el destello de alerta).

---

## 3. Plano Técnico (SDD)

### 3.1 Parámetros nuevos
| Texto en UI | Propiedad | `SortIndex` | Default |
| :--- | :--- | :---: | :--- |
| `Símbolo Subyacente` | `GexUnderlying` | `50` | `"SPX"` |
| `Activo 2 (opcional)` | `GexUnderlying2` | `55` | `"QQQ"` |
| `Activo 3 (opcional)` | `GexUnderlying3` | `56` | `"SPY"` |
| `Activo 4 (opcional)` | `GexUnderlying4` | `57` | `""` |

### 3.2 Modelo y motor
- Nueva clase interna `AssetChain` (Name, Preset, RtdUnderlying, CurrentAtmStrike, IsChainSubscribed, IsBaselineEstablished, ChainSubscribedUtc, StrikePairs, Snapshots, Latest). Lista `_chains` protegida por `lock (_dataLock)`.
- `SyncChains()` reconcilia `_chains` con `GetConfiguredAssetNames()`; las llamadas RTD (`Subscribe` / `UnsubscribePrefix`) se ejecutan fuera del lock.
- `PollChain(AssetChain)` conserva íntegras las fórmulas y guardrails (histéresis `0.75`/`0.65`, `-15..15`, filtro KINETIC `< 20000000.0`, EMA `0.1`/`0.9`, 5 tópicos por contrato).
- `ComputeAssetMetrics(chain, utcNow)` (bajo lock) purga la cola de la cadena y devuelve ratios/flujo/pico por métrica; lo usan `RenderHud` y `EvaluateAlertsFromTimer`.
- Firmas: `EvaluateOptionsConfluenceWithHysteresis(IReadOnlyList<float> ratios, bool hasOptionsData)` y `CheckAlerts(double vol1Sum, double vol2Sum, double deltaSum, IReadOnlyList<float> ratios, bool hasOptionsData, DateTime utcNow)`.

### 3.3 Layout (base × `scale`)
- Fila de cinta: `HudHeight / 2` (3 columnas `hudWidth / 3f`, sin cambios).
- Encabezado de matriz: `24`; cada fila de activo: `26`; pie: `28`.
- Columnas de matriz: nombre `20 %` del ancho + 3 columnas iguales (`KINETIC`, `DEX`, `VANNA`). Encabezado izquierdo = símbolo del gráfico.
- Pie: izquierda barra de confluencia (mitad izquierda), derecha salud TOS (`● TOS (N top) · s`, N = tópicos totales).
- `FloatingHudForm.UpdateSize` usa `VelocityHubIndicator.ComputeFloatingClientHeight()` para crecer/encogerse con el número de activos.

---

## 4. Criterios de Aceptación

- [ ] CA-01: Compila sin errores y sin referencias a la cadena única (`_instrumentPreset`, `_optionsSnapshotsQueue`, etc.).
- [ ] CA-02: `.\scripts\validate-spec.ps1` finaliza con 0 errores.
- [ ] CA-03: `VelocityHubSG.dll` desplegada en `C:\AMP Quantower\Settings\Scripts\Indicators\`.
