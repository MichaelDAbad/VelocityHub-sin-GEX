# SYSTEM_SPEC.md — Especificación Técnica Maestra de `VelocityHub-vX`

> **Documento Vivo SDD**: Este archivo constituye la fuente única de verdad sobre la arquitectura, estructuras de datos, fórmulas cuantitativas, motor de I/O COM RTD, concurrencia, pipeline de renderizado del HUD (en gráfico y flotante), parámetros de configuración y reglas de despliegue de `VelocityHub-vX`. Toda modificación funcional debe actualizar esta especificación.

---

## 1. Arquitectura de Alto Nivel

```mermaid
flowchart LR
    subgraph QT["Quantower Platform"]
        TAPE["Symbol.NewLast (Cinta)"]
        CHART["OnPaintChart / Mouse Events"]
    end

    subgraph TOS["ThinkOrSwim Desktop"]
        RTD["Servidor COM Tos.RTD"]
    end

    subgraph AppDomain["Quantower AppDomain (TOS_RTD_ENGINE_DICT)"]
        STA_COM["Hilo STA (TOS_RTD_SHARED_COM / ComThreadLoop)"]
        SINK["RtdUpdateSink (IRTDUpdateEvent)"]
        DICT["ConcurrentDictionary Values + RefCounts (_topicRefCounts)"]
        RTD <-->|"ConnectData / RefreshData / DisconnectData"| STA_COM
        RTD -->|"UpdateNotify (DispId 10)"| SINK
    end

    subgraph Indicator["VelocityHubIndicator"]
        Q_TICKS["Cola Ticks Cinta (_tapeTicksQueue)"]
        TIMER_500["Timer 500ms (_optionsPollTimer -> OnOptionsPollTimerElapsed)"]
        Q_OPTS["Cola Instantáneas Opciones (_optionsSnapshotsQueue / OptionsMetricSnapshot)"]
        RENDER["Motor Render HUD (RenderHud)"]
        ALERTS["Motor Alertas WAV (PlayAlertSoundAsync -> ThreadPool)"]
    end

    subgraph FloatingSTA["Hilo STA Dedicado (_floatingHudThread)"]
        FORM["FloatingHudForm (WinForms 20 FPS)"]
    end

    TAPE -->|"OnSymbolNewLast + lock(_dataLock)"| Q_TICKS
    DICT --> TIMER_500
    TIMER_500 -->|"ATM +/- 15 + lock(_dataLock)"| Q_OPTS
    Q_TICKS -->|"lock(_dataLock)"| RENDER
    Q_OPTS -->|"lock(_dataLock)"| RENDER
    CHART -->|"Modo Gráfico"| RENDER
    FORM <-->|"PaintHudFloating (isFloating: true)"| RENDER
    RENDER --> ALERTS
```

---

## 2. Estructuras de Datos y Contratos de Dominio

### 2.1 Cola de Ticks de Cinta (`_tapeTicksQueue`)
- **Tipo**: `Queue<Tuple<DateTime, double, double>>` protegida por `lock (_dataLock)`.
- **Campos de cada tupla** (alimentada en `OnSymbolNewLast` al recibir `Symbol.NewLast`):
  - `Item1` (`DateTime`): Marca de tiempo `DateTime.UtcNow`.
  - `Item2` (`double`): Tamaño bruto de la transacción (`last.Size`).
  - `Item3` (`double`): Delta con signo según `last.AggressorFlag`:
    - `AggressorFlag.Buy` -> `+last.Size`
    - `AggressorFlag.Sell` -> `-last.Size`
    - Otro -> `0.0`

### 2.2 Instantánea de Métricas de Opciones (`OptionsMetricSnapshot`)
Clase interna en [`VelocityHubIndicator.cs`](../VelocityHubIndicator.cs) encolada cada `500ms` en `_optionsSnapshotsQueue` (`Queue<OptionsMetricSnapshot>`) y cacheada en `_latestOptionsSnapshot` (última muestra):

| Campo | Tipo | Significado en el Dominio |
| :--- | :--- | :--- |
| `TimestampUtc` | `DateTime` | Timestamp UTC de la muestra (`DateTime.UtcNow`). |
| `KineticCall` / `KineticPut` | `double` | Acumulado Call y Put de **KINETIC** en la cadena de 31 strikes. |
| `GexCall` / `GexPut` | `double` | Acumulado Call y Put de **GEX** (Gamma Exposure). |
| `DexCall` / `DexPut` | `double` | Acumulado Call y Put de **DEX** (Delta Exposure). |
| `VannaCall` / `VannaPut` | `double` | Acumulado Call y Put de **VANNA**. |
| `KineticEma` | `double` | EMA (`0.1`/`0.9`) del total `KINETIC` (`KineticCall + KineticPut`). |
| `GexEma` | `double` | EMA (`0.1`/`0.9`) del total `GEX` (`GexCall + GexPut`). |
| `DexEma` | `double` | EMA (`0.1`/`0.9`) del total `DEX` (`DexCall + DexPut`). |
| `VannaEma` | `double` | EMA (`0.1`/`0.9`) del total `VANNA` (`VannaCall + VannaPut`). |

### 2.3 Catálogo de Instrumentos (`InstrumentPreset`)
Definido en [`InstrumentPreset.cs`](../InstrumentPreset.cs) con 19 configuraciones estáticas en `InstrumentPreset.Presets` y resolución por nombre/alias en `GetByName(string name)` (`NQ` -> `/NQ`, `ES` -> `/ES`, `YM` -> `/YM`, `RTY` -> `IWM`, más fallback genérico):

| `Name` | `Underlying` | `SymbolPrefix` | `StrikeInterval` | `StrikeDecimals` | `IsFuture` | `Exchange` | `ContractMultiplier` | Regla Expiración |
| :--- | :--- | :--- | :---: | :---: | :---: | :---: | :---: | :--- |
| `QQQ` | `QQQ` | `null` | `1.0` | `0` | `false` | `""` | `100.0` | 0DTE diario |
| `SPY` | `SPY` | `null` | `1.0` | `0` | `false` | `""` | `100.0` | 0DTE diario |
| `SPX` | `$SPX` | `SPXW` | `5.0` | `0` | `false` | `""` | `100.0` | 0DTE diario (`SPX` si mensual) |
| `NDX` | `$NDX` | `NDXP` | `10.0` | `0` | `false` | `""` | `100.0` | 0DTE diario (`NDX` si mensual) |
| `/NQ` | `/NQ` | `null` | `10.0` | `0` | `true` | `XCME` | `20.0` | 0DTE futuro CME |
| `/ES` | `/ES` | `null` | `5.0` | `0` | `true` | `XCME` | `50.0` | 0DTE futuro CME |
| `/YM` | `/YM` | `null` | `50.0` | `0` | `true` | `XCME` | `5.0` | 0DTE futuro CME |
| `DIA` | `DIA` | `null` | `1.0` | `0` | `false` | `""` | `100.0` | `UsesWeeklyExpiry` |
| `XLK` | `XLK` | `null` | `1.0` | `0` | `false` | `""` | `100.0` | `UsesWeeklyExpiry` |
| `NVDA` | `NVDA` | `null` | `2.5` | `1` | `false` | `""` | `100.0` | `UsesWeeklyExpiry` |
| `MSFT` | `MSFT` | `null` | `2.5` | `1` | `false` | `""` | `100.0` | `UsesWeeklyExpiry` |
| `AAPL` | `AAPL` | `null` | `2.5` | `1` | `false` | `""` | `100.0` | `UsesWeeklyExpiry` |
| `UVXY` | `UVXY` | `null` | `1.0` | `0` | `false` | `""` | `100.0` | `UsesWeeklyExpiry` |
| `VIX` | `VIX` | `VIXW` | `0.5` | `1` | `false` | `""` | `100.0` | `UsesWednesdayExpiry` (`VIX` si mensual) |
| `USO` | `USO` | `null` | `0.5` | `1` | `false` | `""` | `100.0` | `UsesWeeklyExpiry` |
| `XLE` | `XLE` | `null` | `1.0` | `0` | `false` | `""` | `100.0` | `UsesWeeklyExpiry` |
| `XOP` | `XOP` | `null` | `1.0` | `0` | `false` | `""` | `100.0` | `UsesWeeklyExpiry` |
| `OIH` | `OIH` | `null` | `1.0` | `0` | `false` | `""` | `100.0` | `UsesWeeklyExpiry` |
| `$TICK/Q` | `$TICK/Q` | `null` | `0.0` | `0` | `false` | `""` | `0.0` | N/A |

### 2.4 Modelos Auxiliares (`OptionContract`, `OptionType`, `TopicInfo`, `IRTDUpdateEvent`, `RtdUpdateSink`, `OptionSymbolBuilder`)
- [`OptionContract.cs`](../OptionContract.cs): `Symbol` (`string`), `Strike` (`double`), `Type` (`OptionType`), `IsITM` (`bool`), `IsATM` (`bool`).
- [`OptionType.cs`](../OptionType.cs): `enum OptionType { Call, Put }`.
- [`TopicInfo.cs`](../TopicInfo.cs): `TopicId` (`int`), `Symbol` (`string`), `QuoteType` (`string`), `Value` (`double`), `LastUpdate` (`DateTime`).
- [`IRTDUpdateEvent.cs`](../IRTDUpdateEvent.cs) y [`RtdUpdateSink.cs`](../RtdUpdateSink.cs): Interfaz COM `IDispatch` (`Guid("A43788C1-D91B-11D3-8F39-00C04F3651B8")`) con `UpdateNotify()` (`DispId 10`), `HeartbeatInterval` (`DispId 11`, respaldado por `_heartbeatInterval = 200`) y `Disconnect()` (`DispId 12`).
- [`OptionSymbolBuilder.cs`](../OptionSymbolBuilder.cs): Motor estático de expiraciones y símbolos con tabla `MonthCodes` (`1=F .. 12=Z`), detector de fin de mes hábil `IsLastBusinessDayOfMonth(DateTime date)`, detectores de vencimiento mensual `IsMonthly` / `IsVixMonthly` y constructores de prefijos CME (`ComputeEsPrefix`, `ComputeNqPrefix`, `ComputeYmPrefix`).

---

## 3. Fórmulas y Algoritmos Exactos

### 3.1 Métricas de Velocidad de Cinta (`RenderHud`)
Dado `utcNow = DateTime.UtcNow`, se definen cuatro marcas de corte temporales y se purgan de `_tapeTicksQueue` todos los ticks anteriores a `min(vel1Cutoff, deltaCutoff, vel2Cutoff, avgVolCutoff)`:
- **Volumen V1 (`vol1Sum`)**: $\sum \text{Size}$ para ticks con $t \ge \text{utcNow} - \text{HudVelocityInterval}$ (segundos).
- **Delta (`deltaSum`)**: $\sum \text{SignedDelta}$ para ticks con $t \ge \text{utcNow} - \text{HudDeltaInterval}$ (segundos).
- **Volumen V2 (`vol2Sum`)**: $\sum \text{Size}$ para ticks con $t \ge \text{utcNow} - \text{HudVelocityInterval2}$ (segundos).
- **Volumen Minutos (`avgVolSum`)**: $\sum \text{Size}$ para ticks con $t \ge \text{utcNow} - \text{HudAvgVolMinutes}$ (minutos). *(Nota: en `RenderHud` se muestra `FormatVolumeNumber(avgVolSum)` directamente en la cuarta columna de la fila superior).*
- **Formateo numérico de cinta (`FormatVolumeNumber`)**: Si $|x| \ge 1000$, formatea como `(x / 1000.0).ToString("0.0") + "k"`; en caso contrario, `x.ToString("0")`.

### 3.2 Resolución de Precio Subyacente, ATM con Histéresis y Cadena 0DTE (`OnOptionsPollTimerElapsed`)
Cada `500ms`:
1. **Precio del subyacente ($S$)**: Se consulta en `TosRtdClient.Values` con prioridad `"{_rtdUnderlyingSymbol}:LAST"` $\to$ `":MARK"` $\to$ `":CLOSE"`. Si $S \le 0$, se aborta el ciclo.
2. **Cálculo de ATM (`OptionSymbolBuilder.CalcATM`)**:
   $$\text{ATM}_{\text{raw}} = \text{Round}\left(\frac{S}{\text{StrikeInterval}}, \text{MidpointRounding.AwayFromZero}\right) \times \text{StrikeInterval}$$
3. **Histéresis Anti-Flicker**:
   - Si ya existe un ATM previo (`_currentAtmStrike != 0`) y $|S - \text{\_currentAtmStrike}| \le 0.75 \times \text{StrikeInterval}$, se retiene `candidateAtm = _currentAtmStrike`.
   - Solo se reconstruye y suscribe la cadena (`_subscribedStrikePairs`) si `!_isChainSubscribed` (primera vez) o si `candidateAtm != _currentAtmStrike` y $|S - \text{\_currentAtmStrike}| > 0.65 \times \text{StrikeInterval}$.
4. **Suscripción de Cadena (`ATM ± 15`)**:
   - Expiración: `expDate = OptionSymbolBuilder.Get0DteExpiration(OptionSymbolBuilder.GetEasternTime())` (avanza al día siguiente si `Hour >= 18` EST y salta sábados/domingos).
   - Para $i \in [-15, +15]$ (31 strikes), se construyen los símbolos Call y Put con `OptionSymbolBuilder.BuildSymbol` y se suscriben 6 tópicos por contrato: `"VOLUME"`, `"BID"`, `"ASK"`, `"LAST"`, `"GAMMA"`, `"DELTA"` ($31 \times 2 \times 6 = 372$ tópicos RTD).

### 3.3 Fórmulas Instantáneas de Opciones por Strike (`OnOptionsPollTimerElapsed`)
Para cada par `(callSym, putSym)` en `_subscribedStrikePairs`, sean $B, A, V, \Gamma, \Delta$ las cotizaciones RTD del contrato (Call o Put), $S$ el precio del subyacente y $M_{\text{mult}}$ el `ContractMultiplier`:

1. **Precio Medio ($P_{\text{mid}}$)**:
   $$P_{\text{mid}} = \frac{B + A}{2}$$
2. **KINETIC (`KineticCall` / `KineticPut`)**:
   - Factor armónico de spread:
     $$H = \begin{cases} \dfrac{B \cdot A}{B + A} & \text{si } B + A \neq 0 \\ P_{\text{mid}} & \text{si } B + A = 0 \end{cases}$$
   - Volumen ponderado por apertura de spread:
     $$V_{\text{adj}} = \begin{cases} V \cdot \left(\dfrac{P_{\text{mid}}}{H}\right) & \text{si } H \neq 0 \\ V & \text{si } H = 0 \end{cases}$$
   - Aporte al acumulado (con filtro anti-outlier $V_{\text{adj}} < 20{,}000{,}000$ y $P_{\text{mid}} > 0$):
     $$\text{KINETIC} \mathrel{+}= \begin{cases} V_{\text{adj}} \cdot M_{\text{mult}} \cdot P_{\text{mid}} & \text{si } V_{\text{adj}} < 20{,}000{,}000 \text{ y } P_{\text{mid}} > 0 \\ 0 & \text{en otro caso} \end{cases}$$
3. **GEX (`GexCall` / `GexPut`)**:
   - Fallback de Gamma: $\Gamma_{\text{eff}} = (\Gamma == 0) ? 0.001 : \Gamma$.
   $$\text{GEX} \mathrel{+}= V \cdot |\Gamma_{\text{eff}}| \cdot S^2 \cdot 0.01 \cdot M_{\text{mult}}$$
4. **DEX (`DexCall` / `DexPut`)**:
   $$\text{DEX} \mathrel{+}= V \cdot |\Delta| \cdot S \cdot 0.01 \cdot M_{\text{mult}}$$
5. **VANNA (`VannaCall` / `VannaPut`)**:
   $$\text{VANNA} \mathrel{+}= (V \cdot |\Delta| \cdot 0.01) \cdot S \cdot 0.01 \cdot M_{\text{mult}}$$
6. **Suavizado Exponencial (EMA `0.1` / `0.9`)**:
   - Si existe muestra previa $t-1$ en `_optionsSnapshotsQueue`:
     $$\text{EMA}_t = 0.1 \cdot (\text{Call}_t + \text{Put}_t) + 0.9 \cdot \text{EMA}_{t-1}$$
   - Si es la primera muestra: $\text{EMA}_0 = \text{Call}_0 + \text{Put}_0$.

### 3.4 Diferencial en Ventana Deslizante y Clasificación Visual (`RenderHud` y `FormatOptionMetricCell`)
En cada ciclo de pintado (`RenderHud`):
1. Para cada métrica $k \in \{\text{KINETIC}, \text{GEX}, \text{DEX}, \text{VANNA}\}$ con intervalo configurable $I_k$ segundos, se busca en `_optionsSnapshotsQueue` la muestra histórica $S_{\text{ref}}$ cuyo timestamp minimiza $|S.\text{TimestampUtc} - (\text{utcNow} - I_k)|$.
2. El flujo incremental de Calls y Puts en la ventana es:
   $$\Delta \text{Call}_k = \max(0, \text{Última}.\text{Call}_k - S_{\text{ref}}.\text{Call}_k), \quad \Delta \text{Put}_k = \max(0, \text{Última}.\text{Put}_k - S_{\text{ref}}.\text{Put}_k)$$
3. Evaluación en `FormatOptionMetricCell(callFlow, putFlow, hasData, emaBaseline)`:
   - Sea $\text{Total} = \Delta \text{Call}_k + \Delta \text{Put}_k$.
   - Si $\text{Total} \le 0$:
     - Si `hasData == true` (el acumulado bruto en `_latestOptionsSnapshot` es distinto de 0): devuelve `("FLAT", Color.DarkGray, 0.5f)`.
     - Si `hasData == false`: devuelve `("NO VOL", Color.DarkOrange, 0.5f)`.
   - Si $\text{Total} > 0$:
     - **Detección de Pico (`⚡`)**: `isSpike = emaBaseline > 0.0 && Total > emaBaseline * 1.15`.
     - **Texto (`FormatDollarFlow`)**: Formatea en dólares (`$X` si $<1\text{K}$, `$XK` si $\ge 1\text{K}$, `$X.XM` si $\ge 1\text{M}$) seguido de `" ⚡"` si `isSpike`.
     - **Ratio de Dominancia Call**: `callRatio = (float)(callFlow / Total)`.
     - **Color**:
       - Si `callRatio >= 0.5f`: `isSpike ? Color.FromArgb(255, 0, 220, 100) : AskColor`.
       - Si `callRatio < 0.5f`: `isSpike ? Color.FromArgb(255, 255, 80, 80) : BidColor`.

### 3.5 Lógica de Alertas Sonoras y Confluencia (`RenderHud` y `PlayAlertSoundAsync`)
Todas las alertas aplican un *cooldown* mínimo de `1.0` segundo (`(utcNow - lastAlert).TotalSeconds > 1.0`) y reproducen el archivo `.wav` de forma asíncrona en `ThreadPool.QueueUserWorkItem` mediante `System.Media.SoundPlayer.PlaySync()`:
- **Alerta Velocidad V1**: `EnableHudVelocityAlert1 && vol1Sum >= HudVelocityAlertThreshold1`.
- **Alerta Velocidad V2**: `EnableHudVelocityAlert2 && vol2Sum >= HudVelocityAlertThreshold2`.
- **Estado y Alerta de Confluencia**:
  - Sea $T = \text{ConfluenceThreshold} / 100.0$.
  - **Confluencia Alcista (`isBullishOptionsConfluence`)**: Las 4 métricas (`KINETIC`, `GEX`, `DEX`, `VANNA`) tienen simultáneamente $\text{callRatio} \ge T$.
  - **Confluencia Bajista (`isBearishOptionsConfluence`)**: Las 4 métricas tienen simultáneamente $\text{callRatio} \le 1 - T$.
  - **Disparo de Alerta**: Si `EnableConfluenceAlert` está activo, `(isBullishOptionsConfluence && deltaSum >= ConfluenceMinDelta)` o `(isBearishOptionsConfluence && deltaSum <= -ConfluenceMinDelta)`, y además `(!ConfluenceRequiresVolume || vol1Sum >= HudVelocityAlertThreshold1)`.

---

## 4. Motor de I/O, Concurrencia y Ciclo de Vida

### 4.1 Modelo de Hilos y Sincronización
El sistema coordina **5 contextos de ejecución concurrentes**:
1. **Hilo de Eventos de Datos de Quantower (`OnSymbolNewLast`)**: Recibe `Symbol.NewLast` y encola en `_tapeTicksQueue` bajo `lock (_dataLock)`.
2. **Hilo de Timer de Muestreo (`_optionsPollTimer` -> `OnOptionsPollTimerElapsed`, cada `500ms`)**: Lee `TosRtdClient.Values` (`ConcurrentDictionary`), gestiona suscripciones RTD y encola en `_optionsSnapshotsQueue` bajo `lock (_dataLock)`.
3. **Hilo de Renderizado de Quantower (`OnPaintChart` / Mouse Events)**: Purga y lee `_tapeTicksQueue` y `_optionsSnapshotsQueue` bajo `lock (_dataLock)` y dibuja en el `Graphics` del gráfico.
4. **Hilo STA de Ventana Flotante (`_floatingHudThread`)**: Creado en `StartFloatingHud()` bajo `lock (s_FloatingHudGlobalLock)` con `ApartmentState.STA` e `IsBackground = true`. Ejecuta `Application.Run(new ApplicationContext(form))` con su propio `System.Windows.Forms.Timer` de `50ms` (`20 FPS`) que invoca `PaintHudFloating` -> `RenderHud(..., isFloating: true)`.
5. **Hilo STA Compartido COM RTD (`TOS_RTD_SHARED_COM` / `ComThreadLoop`)**: Único por `AppDomain` (`AppDomain.CurrentDomain.GetData("TOS_RTD_ENGINE_DICT")`), con `ApartmentState.STA`, bucle de `100ms` que ejecuta `Application.DoEvents()`, procesa hasta 100 desuscripciones (`_unsubscribeQueue` -> `UnsubscribeTopicInternal`) y 100 suscripciones (`_subscribeQueue` -> `SubscribeTopicInternal`) por iteración e invoca `_rtdServer.RefreshData(ref topicCount)` (`RefreshRtdTopics`).

### 4.2 Ciclo de Vida (`OnInit` / `OnClear` / `Dispose`)
- **`OnInit()`**:
  - Restaura `_customHudX` / `_customHudY` si `CustomHudX >= 0` / `CustomHudY >= 0`.
  - Suscribe `CurrentChart.MouseDown`, `MouseMove`, `MouseUp` y `Symbol.NewLast`.
  - Si `FloatingHud && ShowHud`, lanza `StartFloatingHud()`.
  - Si `ShowOptionsRow == true`, resuelve `InstrumentPreset.GetByName(GexUnderlying)`, inicia `TosRtdClient`, suscribe `LAST`, `MARK`, `CLOSE` del subyacente y arranca el timer `_optionsPollTimer` (`500ms`).
- **`OnClear()`**:
  - Invoca `StopFloatingHud()` y `FloatingHudForm.CloseAllFormsForIndicator(this)`.
  - Desuscribe `MouseDown`, `MouseMove`, `MouseUp` y `Symbol.NewLast`.
  - Vacía `_tapeTicksQueue` y `_optionsSnapshotsQueue` bajo `lock (_dataLock)`.
  - Detiene y libera `_optionsPollTimer` (`Stop()` + `Dispose()`).
  - Libera `_rtdClient?.Dispose()` (el cual ejecuta `ClearAll()` decrementando `_topicRefCounts` y, si `_activeClientInstances <= 0`, agenda `_idleGraceTimer` de `5000ms` hacia estado `"Idle (COM Thread alive)"`).

---

## 5. Pipeline de Renderizado y Modos de Salida del HUD

### 5.1 Dimensionamiento y Posicionamiento (`RenderHud`)
- **Escala**: `scale = (float)HudScale`.
- **Ancho**: `hudWidth = HudWidth * scale`.
- **Alto**: Si `ShowOptionsRow == true`, `hudHeight = HudHeight * scale` (dividido en 2 filas iguales de `hudHeight / 2`); si `ShowOptionsRow == false`, `hudHeight = (HudHeight / 2f) * scale` (1 sola fila).
- **Coordenadas `(hudX, hudY)`**:
  - Si `isFloating == true`: `(0, 0)` relativo al área cliente de `FloatingHudForm`.
  - Si tiene posición manual arrastrada (`_customHudX` / `_customHudY`): acotada dentro de los límites de `chartBounds` (`Math.Max(chartBounds.Left, Math.Min(..., chartBounds.Right - hudWidth))`).
  - Por defecto (Auto): `hudX = chartBounds.Right - HudMarginX - hudWidth`, `hudY = chartBounds.Bottom - HudMarginY - hudHeight`.

### 5.2 Capas Gráficas GDI+ del HUD
1. **Fondo Redondeado y Modo Camaleón**:
   - Ruta redondeada con radio `8 * scale` (`CreateRoundedRectPath`).
   - Si `EnableDynamicBackground == true`: cuando hay confluencia alcista (`isBullishOptionsConfluence && deltaSum > 0`), mezcla `40% HudBgColor + 60% AskColor`; cuando hay confluencia bajista (`isBearishOptionsConfluence && deltaSum < 0`), mezcla `40% HudBgColor + 60% BidColor`.
   - Relleno sólido con opacidad `alpha = (int)(255 * (HudOpacity / 100f))` + `LinearGradientBrush` vertical suave (`30 * (HudOpacity / 100f)`) del color direccional del Delta (`AskColor`, `BidColor` o `Color.Gray`).
2. **Borde y Separadores**:
   - Borde de `2px` azul celeste (`Color.FromArgb(220, 0, 180, 255)`) durante arrastre (`_isDraggingHud`), o `1px` `BorderColor` en reposo.
   - 3 divisores verticales (`colWidth = hudWidth / 4f`) y 1 divisor horizontal central si `ShowOptionsRow == true`.
3. **Tipografía Adaptativa (`DrawAutoFitText`)**:
   - Fuentes `"Segoe UI"` escaladas proporcionalmente. Si el texto del valor supera el ancho de la celda (`maxValueWidth`), `DrawAutoFitText` reduce iterativamente el tamaño de fuente en pasos de `1f * scale` (hasta un mínimo de `8f * scale`), liberando cada `Font` intermedia con `font.Dispose()`.
4. **Celdas de Datos (4 Columnas x 2 Filas)**:
   - **Fila 1 (Cinta)**: `DELTA / {HudDeltaInterval}s`, `VOL / {HudVelocityInterval}s`, `VOL / {HudVelocityInterval2}s`, `VOL / {HudAvgVolMinutes}m`.
   - **Fila 2 (Opciones, si `ShowOptionsRow`)**: `KINETIC / {KineticIntervalSeconds}s`, `GEX / {GexIntervalSeconds}s`, `DEX / {DexIntervalSeconds}s`, `VANNA / {VannaIntervalSeconds}s`.
5. **Barra Inferior de Polaridad**:
   - Píldora inferior de `4 * scale` px de alto coloreada según el signo del Delta.

### 5.3 Interacción de Ratón en Gráfico y Modo Ventana Flotante (`FloatingHudForm`)
- **En Gráfico (`OnChartMouseDown` / `Move` / `Up`)**:
  - Clic izquierdo + arrastrar (`> 3px`) sobre `_hudBounds` mueve el HUD y persiste `CustomHudX` / `CustomHudY`.
  - Doble clic izquierdo, clic derecho o clic central sobre el HUD invoca `ResetHudPosition` (`CustomHudX = -1`, `CustomHudY = -1`).
- **En Ventana Flotante ([`FloatingHudForm.cs`](../FloatingHudForm.cs))**:
  - Formulario sin bordes con `Region` redondeada, `BackColor` RGB sólido (`Alpha = 255`) y `Opacity` en rango `[0.2, 1.0]`.
  - Arrastre nativo Win32 mediante `ReleaseCapture()` + `SendMessage(Handle, WM_NCLBUTTONDOWN, HTCAPTION, 0)` y botón `'x'` superior derecho para cerrar y volver al modo gráfico (`_indicator.FloatingHud = false`).
  - Menú contextual (`ContextMenuStrip`): `"Siempre visible (TopMost)"`, `"Centrar en pantalla"` y `"Cerrar HUD flotante"`.

---

## 6. Parámetros de Configuración (`[InputParameter]` y `Settings`)

Definidos en [`VelocityHubIndicator.cs`](../VelocityHubIndicator.cs):

| Categoría / Texto en UI | Propiedad C# | `SortIndex` | Tipo | Valor por Defecto | Rango / Notas |
| :--- | :--- | :---: | :--- | :--- | :--- |
| `1. HUD \| Mostrar HUD` | `ShowHud` | `10` | `bool` | `true` | Sincroniza `SyncFloatingHudState()` |
| `1. HUD \| Modo Flotante (Fuera del Gráfico)` | `FloatingHud` | `11` | `bool` | `false` | Lanza/detiene `FloatingHudForm` |
| `1. HUD \| Flotante Siempre Visible (TopMost)` | `FloatingHudTopMost` | `12` | `bool` | `true` | Actualiza `TopMost` en vivo |
| `1. HUD \| Mostrar Fila Opciones (GEX/KINETIC)` | `ShowOptionsRow` | `15` | `bool` | `true` | Activa cliente RTD y 2da fila |
| `1. HUD \| Intervalo Delta (s)` | `HudDeltaInterval` | `20` | `int` | `5` | Ventana Delta cinta (s) |
| `1. HUD \| Intervalo Velocity 1 (s)` | `HudVelocityInterval` | `30` | `int` | `5` | Ventana Volumen 1 (s) |
| `1. HUD \| Intervalo Velocity 2 (s)` | `HudVelocityInterval2` | `40` | `int` | `60` | Ventana Volumen 2 (s) |
| `1. HUD \| Minutos Promedio Vol (m)` | `HudAvgVolMinutes` | `45` | `int` | `5` | Ventana Volumen (minutos) |
| `2. Alertas \| V1: Habilitar` | `EnableHudVelocityAlert1` | `50` | `bool` | `false` | Alerta sonora V1 |
| `2. Alertas \| V1: Umbral de Volumen` | `HudVelocityAlertThreshold1` | `60` | `int` | `5000` | Umbral Vol 1 |
| `2. Alertas \| V1: Archivo de Sonido (.wav)` | `HudVelocityAlertCustomSound1` | `70` | `string` | `""` | También expuesto vía `SettingItemFile` (`SortIndex = 70`) |
| `2. Alertas \| V2: Habilitar` | `EnableHudVelocityAlert2` | `80` | `bool` | `false` | Alerta sonora V2 |
| `2. Alertas \| V2: Umbral de Volumen` | `HudVelocityAlertThreshold2` | `90` | `int` | `15000` | Umbral Vol 2 |
| `2. Alertas \| V2: Archivo de Sonido (.wav)` | `HudVelocityAlertCustomSound2` | `95` | `string` | `""` | También expuesto vía `SettingItemFile` (`SortIndex = 100`) |
| `2. Alertas \| Confluencia: Habilitar` | `EnableConfluenceAlert` | `100` | `bool` | `false` | Alerta de confluencia |
| `2. Alertas \| Confluencia: % Mínimo de Flujo` | `ConfluenceThreshold` | `101` | `int` | `80` | Porcentaje `0..100` |
| `2. Alertas \| Confluencia: Delta Mínimo` | `ConfluenceMinDelta` | `102` | `int` | `200` | Delta mínimo requerido |
| `2. Alertas \| Confluencia: Exigir Alto Vol V1` | `ConfluenceRequiresVolume` | `103` | `bool` | `true` | Exige `Vol1 >= Threshold1` |
| `2. Alertas \| Confluencia: Archivo de Sonido (.wav)` | `ConfluenceAlertCustomSound` | `104` | `string` | `""` | También expuesto vía `SettingItemFile` (`SortIndex = 105`) |
| `3. Visual \| Escala` | `HudScale` | `110` | `double` | `1.0` | Rango `0.5` a `3.0` (paso `0.1`) |
| `3. Visual \| Ancho (Px)` | `HudWidth` | `111` | `int` | `640` | Ancho base en píxeles |
| `3. Visual \| Alto (Px)` | `HudHeight` | `112` | `int` | `150` | Alto base con 2 filas |
| `3. Visual \| Margen X (Derecha)` | `HudMarginX` | `113` | `int` | `150` | Margen derecho en modo auto |
| `3. Visual \| Margen Y (Abajo)` | `HudMarginY` | `114` | `int` | `300` | Margen inferior en modo auto |
| `3. Visual \| Opacidad (0-100)` | `HudOpacity` | `115` | `int` | `85` | Rango `0.0` a `100.0` (paso `5.0`) |
| `3. Visual \| Fondo Dinámico (Camaleón)` | `EnableDynamicBackground` | `115` | `bool` | `true` | Tiñe el fondo en confluencia |
| `3. Visual \| Posición X Manual (-1 = Auto)` | `CustomHudX` | `116` | `int` | `-1` | Rango `-1` a `10000` |
| `3. Visual \| Color Fondo Base` | `HudBgColor` | `116` | `Color` | `ARGB(220, 12, 14, 18)` | Fondo oscuro base |
| `3. Visual \| Posición Y Manual (-1 = Auto)` | `CustomHudY` | `117` | `int` | `-1` | Rango `-1` a `10000` |
| `3. Visual \| Color Positivo (Ask)` | `AskColor` | `117` | `Color` | `ARGB(190, 0, 150, 255)` | Azul alcista |
| `3. Visual \| Posición X Ventana Flotante (-1 = Auto)` | `FloatingHudX` | `118` | `int` | `-1` | Rango `-1` a `10000` |
| `3. Visual \| Color Negativo (Bid)` | `BidColor` | `118` | `Color` | `ARGB(190, 255, 50, 50)` | Rojo bajista |
| `3. Visual \| Posición Y Ventana Flotante (-1 = Auto)` | `FloatingHudY` | `119` | `int` | `-1` | Rango `-1` a `10000` |
| `3. Visual \| Color Texto Vol 1` | `Vol1Color` | `119` | `Color` | `Color.White` | Texto V1 |
| `3. Visual \| Color Texto Vol 2` | `Vol2Color` | `120` | `Color` | `Color.White` | Texto V2 |
| `3. Visual \| Color Texto Avg Vol` | `AvgVolColor` | `121` | `Color` | `RGB(255, 200, 50)` | Texto Vol minutos |
| `3. Visual \| Color Etiquetas (Ej: DELTA)` | `LabelColor` | `122` | `Color` | `Color.DarkGray` | Etiquetas de celda |
| `3. Visual \| Color Tiempos (Ej: 60s)` | `TimeColor` | `123` | `Color` | `Color.WhiteSmoke` | Sufijos de tiempo |
| `3. Visual \| Color Borde` | `BorderColor` | `124` | `Color` | `RGB(100, 100, 120)` | Borde del HUD |
| `3. Visual \| Color Separadores` | `SeparatorColor` | `125` | `Color` | `RGB(255, 255, 255)` | Líneas divisoras |
| `4. Opciones \| Símbolo Subyacente` | `GexUnderlying` | `200` | `string` | `"NDX"` | Preset de `InstrumentPreset` |
| `4. Opciones \| Intervalo KINETIC (s)` | `KineticIntervalSeconds` | `201` | `int` | `60` | Ventana KINETIC (s) |
| `4. Opciones \| Intervalo GEX (s)` | `GexIntervalSeconds` | `202` | `int` | `60` | Ventana GEX (s) |
| `4. Opciones \| Intervalo DEX (s)` | `DexIntervalSeconds` | `203` | `int` | `60` | Ventana DEX (s) |
| `4. Opciones \| Intervalo VANNA (s)` | `VannaIntervalSeconds` | `204` | `int` | `60` | Ventana VANNA (s) |

---

## 7. Reglas de Compilación y Despliegue (Speed Kit)

Definidas en [`VelocityHubIndicator.csproj`](../VelocityHubIndicator.csproj):
1. **Target Framework y Referencias**:
   - `<TargetFramework>net8.0-windows7.0</TargetFramework>`, `<UseWindowsForms>true</UseWindowsForms>`, `<DisableImplicitFrameworkReferences>true</DisableImplicitFrameworkReferences>`, `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>`.
   - Referencias explícitas con `<Private>false</Private>` hacia `C:\Program Files\dotnet\shared\Microsoft.NETCore.App\10.0.13\*.dll`, `C:\Program Files\dotnet\shared\Microsoft.WindowsDesktop.App\10.0.13\*.dll` y `C:\AMP Quantower\TradingPlatform\v1.146.7\bin\TradingPlatform.BusinessLayer.dll`.
2. **Artefacto de Salida**:
   - `<AssemblyName>VelocityHub-vX</AssemblyName>` $\to$ genera `bin\<Configuration>\net8.0-windows7.0\VelocityHub-vX.dll`.
3. **Target Post-Build (`CopyToQuantower`)**:
   - Copia **exclusivamente** `$(TargetPath)` (`VelocityHub-vX.dll`) hacia `C:\AMP Quantower\Settings\Scripts\Indicators` sin arrastrar archivos `.pdb`, `.deps.json` ni DLLs del framework.

---

## 8. Notas de Deuda Técnica Conocida (`[POR CONFIRMAR]` / Futuras Specs Nivel 2)

Los siguientes comportamientos existen en la línea base actual y se preservan tal cual hasta que se aborden mediante Specs individuales de Nivel 2:
- **Purga de `_optionsSnapshotsQueue` dependiente del renderizado**: La cola de instantáneas de opciones (`_optionsSnapshotsQueue`) se desencola dentro de `RenderHud` (cuando `ShowHud == true`).
- **Reactividad al cambiar `GexUnderlying` o `ShowOptionsRow` en caliente**: La inicialización del cliente RTD y del timer `_optionsPollTimer` ocurre en `OnInit()`.
- **Colisión menor de `SortIndex`**: Algunos `[InputParameter]` visuales comparten `SortIndex` (`115..119`) y los `SettingItemFile` de audio se agregan en `Settings` además de las propiedades `string` decoradas con `[InputParameter]`.
