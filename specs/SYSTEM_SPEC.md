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
- **Retención (SPEC-020 / SPEC-023)**: `GetTapeRetentionSeconds()` = máx(`HudVelocityInterval`, `HudVelocityInterval2`, `HudDeltaInterval`). **Ninguna purga** (`OnSymbolNewLast`, `RenderHud`, `EvaluateAlertsFromTimer`) puede recortar la cola por debajo de ese periodo.

### 2.2 Instantánea de Métricas de Opciones (`OptionsMetricSnapshot`)
Clase interna en [`VelocityHubIndicator.cs`](../VelocityHubIndicator.cs) encolada cada `500ms` en `_optionsSnapshotsQueue` (`Queue<OptionsMetricSnapshot>`) y cacheada en `_latestOptionsSnapshot` (última muestra):

| Campo | Tipo | Significado en el Dominio |
| :--- | :--- | :--- |
| `TimestampUtc` | `DateTime` | Timestamp UTC de la muestra (`DateTime.UtcNow`). |
| `KineticCall` / `KineticPut` | `double` | Acumulado Call y Put de **KINETIC** en la cadena de 31 strikes. |
| `DexCall` / `DexPut` | `double` | Acumulado Call y Put de **DEX** (Delta Exposure). |
| `VannaCall` / `VannaPut` | `double` | Acumulado Call y Put de **VANNA**. |
| `KineticEma` | `double` | EMA (`0.1`/`0.9`) del total `KINETIC` (`KineticCall + KineticPut`). |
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
- [`IRTDUpdateEvent.cs`](../IRTDUpdateEvent.cs) y [`RtdUpdateSink.cs`](../RtdUpdateSink.cs): Interfaz COM `IDispatch` (`Guid("A43788C1-D91B-11D3-8F39-00C04F3651B8")`) con `UpdateNotify()` (`DispId 10`), `HeartbeatInterval` (`DispId 11`, respaldado por `_heartbeatInterval = 200`) y `Disconnect()` (`DispId 12`, que despacha `OnDisconnectAction` hacia `HandleDisconnect` para reconexión automática resiliente).
- [`OptionSymbolBuilder.cs`](../OptionSymbolBuilder.cs): Motor estático de expiraciones y símbolos con tabla `MonthCodes` (`1=F .. 12=Z`), detector de fin de mes hábil `IsLastBusinessDayOfMonth(DateTime date)`, detectores de vencimiento mensual `IsMonthly` / `IsVixMonthly` y constructores de prefijos CME (`ComputeEsPrefix`, `ComputeNqPrefix`, `ComputeYmPrefix`).

### 2.5 Cadena por Activo (`AssetChain`) y Matriz Multiactivo (SPEC-024)
Clase interna `AssetChain` (una por activo configurado; lista `_chains` protegida por `lock (_dataLock)`): `Name`, `Preset` (`InstrumentPreset`), `RtdUnderlying`, `CurrentAtmStrike`, `IsChainSubscribed`, `IsBaselineEstablished`, `ChainSubscribedUtc`, `StrikePairs` (31 pares Call/Put), `Snapshots` (`Queue<OptionsMetricSnapshot>`) y `Latest`.
- **Slots de activo**: `GexUnderlying` (default `"SPX"`), `GexUnderlying2` (`"QQQ"`), `GexUnderlying3` (`"SPY"`), `GexUnderlying4` (`""`). `GetConfiguredAssetNames()` ignora vacíos y duplicados (sin distinguir mayúsculas) y usa `"SPX"` si todos están vacíos.
- **Sincronización**: `SyncChains()` crea la cadena de un slot nuevo y, para un slot eliminado, descarta la cadena y ejecuta `UnsubscribePrefix`; las llamadas RTD se hacen fuera del lock.
- **Vista de métricas**: `ComputeAssetMetrics(chain, utcNow)` (bajo lock) purga la cola y devuelve `AssetMetricsView` (ratios Call de KINETIC/DEX/VANNA, flujo presente y pico `⚡` por métrica). Lo consumen `RenderHud` y `EvaluateAlertsFromTimer`.
- **Carga RTD**: `31 × 2 × 5 = 310` tópicos por activo (`930` con 3 activos).

---

## 3. Fórmulas y Algoritmos Exactos

### 3.1 Métricas de Velocidad de Cinta (`RenderHud`)
Dado `utcNow = DateTime.UtcNow`, se definen tres marcas de corte temporales y se purgan de `_tapeTicksQueue` todos los ticks anteriores a `min(vel1Cutoff, deltaCutoff, vel2Cutoff)`:
- **Delta (`deltaSum`)**: $\sum \text{SignedDelta}$ para ticks con $t \ge \text{utcNow} - \text{HudDeltaInterval}$ (segundos). Columna 1.
- **Volumen V1 (`vol1Sum`)**: $\sum \text{Size}$ para ticks con $t \ge \text{utcNow} - \text{HudVelocityInterval}$ (segundos). Columna 2.
- **Volumen V2 (`vol2Sum`)**: $\sum \text{Size}$ para ticks con $t \ge \text{utcNow} - \text{HudVelocityInterval2}$ (segundos). Columna 3.
- *(Nota: En SPEC-023 se eliminó la métrica `VOL / 5m` para obtener una cuadrícula simétrica 3x2).*
- **Formateo numérico de cinta (`FormatVolumeNumber`)**: Si $|x| \ge 1000$, formatea como `(x / 1000.0).ToString("0.0") + "k"`; en caso contrario, `x.ToString("0")`.

### 3.2 Resolución de Precio Subyacente, ATM con Histéresis y Cadena 0DTE (`OnOptionsPollTimerElapsed`)
Cada `500ms` (**SPEC-024**: el ciclo se repite de forma independiente para cada activo configurado en `PollChain(AssetChain)`; ATM, cadena y colas son por activo):
1. **Precio del subyacente ($S$)**: Se consulta en `TosRtdClient.Values` con prioridad `"{_rtdUnderlyingSymbol}:LAST"` $\to$ `":MARK"` $\to$ `":CLOSE"`. Si $S \le 0$, se aborta el ciclo.
2. **Cálculo de ATM (`OptionSymbolBuilder.CalcATM`)**:
   $$\text{ATM}_{\text{raw}} = \text{Round}\left(\frac{S}{\text{StrikeInterval}}, \text{MidpointRounding.AwayFromZero}\right) \times \text{StrikeInterval}$$
3. **Histéresis Anti-Flicker**:
   - Si ya existe un ATM previo (`_currentAtmStrike != 0`) y $|S - \text{\_currentAtmStrike}| \le 0.75 \times \text{StrikeInterval}$, se retiene `candidateAtm = _currentAtmStrike`.
   - Solo se reconstruye y suscribe la cadena (`_subscribedStrikePairs`) si `!_isChainSubscribed` (primera vez) o si `candidateAtm != _currentAtmStrike` y $|S - \text{\_currentAtmStrike}| > 0.65 \times \text{StrikeInterval}$.
4. **Suscripción de Cadena (`ATM ± 15`)**:
   - Expiración: `expDate = OptionSymbolBuilder.Get0DteExpiration(OptionSymbolBuilder.GetEasternTime())` (avanza al día siguiente si `Hour >= 18` EST y salta sábados/domingos).
   - Para $i \in [-15, +15]$ (31 strikes), se construyen los símbolos Call y Put con `OptionSymbolBuilder.BuildSymbol` y se suscriben 5 tópicos por contrato: `"VOLUME"`, `"BID"`, `"ASK"`, `"LAST"`, `"DELTA"` ($31 \times 2 \times 5 = 310$ tópicos RTD). *(Nota: `"GAMMA"` se eliminó en SPEC-023 al suprimirse la métrica GEX).*

### 3.3 Fórmulas Instantáneas de Opciones por Strike (`OnOptionsPollTimerElapsed`)
Para cada par `(callSym, putSym)` en `_subscribedStrikePairs`, sean $B, A, V, \Delta$ las cotizaciones RTD del contrato (Call o Put), $S$ el precio del subyacente y $M_{\text{mult}}$ el `ContractMultiplier`:

1. **Precio Medio ($P_{\text{mid}}$)**:
   $$P_{\text{mid}} = \frac{B + A}{2}$$
2. **KINETIC (`KineticCall` / `KineticPut`)**:
   - Factor armónico de spread:
     $$H = \begin{cases} \dfrac{B \cdot A}{B + A} & \text{si } B + A \neq 0 \\ P_{\text{mid}} & \text{si } B + A = 0 \end{cases}$$
   - Volumen ponderado por apertura de spread:
     $$V_{\text{adj}} = \begin{cases} V \cdot \left(\dfrac{P_{\text{mid}}}{H}\right) & \text{si } H \neq 0 \\ V & \text{si } H = 0 \end{cases}$$
   - Aporte al acumulado (con filtro anti-outlier $V_{\text{adj}} < 20{,}000{,}000$ y $P_{\text{mid}} > 0$):
     $$\text{KINETIC} \mathrel{+}= \begin{cases} V_{\text{adj}} \cdot M_{\text{mult}} \cdot P_{\text{mid}} & \text{si } V_{\text{adj}} < 20{,}000{,}000 \text{ y } P_{\text{mid}} > 0 \\ 0 & \text{en otro caso} \end{cases}$$
3. **DEX (`DexCall` / `DexPut`)**:
   $$\text{DEX} \mathrel{+}= V \cdot |\Delta| \cdot S \cdot 0.01 \cdot M_{\text{mult}}$$
4. **VANNA (`VannaCall` / `VannaPut`)**:
   $$\text{VANNA} \mathrel{+}= (V \cdot |\Delta| \cdot 0.01) \cdot S \cdot 0.01 \cdot M_{\text{mult}}$$
5. **Suavizado Exponencial de Flujo de Ventana (EMA `0.1` / `0.9` — SPEC-010)**:
   - Para mantener la misma escala temporal con el flujo de la ventana mostrado en el HUD (`totalFlow`), la entrada de la EMA es el diferencial incremental en la ventana deslizante:
     $$\text{TotalFlow}_k = \max(0, (\text{Call}_t + \text{Put}_t) - (S_{\text{ref}}.\text{Call} + S_{\text{ref}}.\text{Put}))$$
   - Si existe muestra previa $t-1$ en `_optionsSnapshotsQueue`:
     $$\text{EMA}_t = 0.1 \cdot \text{TotalFlow}_k + 0.9 \cdot \text{EMA}_{t-1}$$
   - Si es la primera muestra válida tras conectar RTD: $\text{EMA}_0 = \text{TotalFlow}_k = 0$. Muestras con volumen nulo durante el warm-up inicial de RTD no se encolan, evitando deltas espurios de arranque.

### 3.4 Diferencial en Ventana Deslizante y Clasificación Visual (`RenderHud` y `FormatOptionMetricCell`)
En cada ciclo de pintado (`RenderHud`):
1. Para cada métrica $k \in \{\text{KINETIC}, \text{DEX}, \text{VANNA}\}$ con intervalo configurable $I_k$ segundos, se busca en `_optionsSnapshotsQueue` la muestra histórica $S_{\text{ref}}$ cuyo timestamp minimiza $|S.\text{TimestampUtc} - (\text{utcNow} - I_k)|$.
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
4. **Visualización del Ratio Porcentual de Flujo (SPEC-018)**:
   - En la esquina superior derecha de cada celda de opciones se renderiza con `timeFont` el porcentaje del flujo del bando dominante (Enfoque A):
     - Si $\text{callRatio} \ge 0.5$: porcentaje de compras (`AskColor`, o `DarkGray` si es $50\%$).
     - Si $\text{callRatio} < 0.5$: porcentaje de ventas dominantes `(1 - callRatio) * 100%` en rojo (`BidColor`).
     - Si no hay datos: no se dibuja.

### 3.5 Lógica de Alertas Sonoras y Confluencia (`CheckAlerts`, `EvaluateAlertsFromTimer` y `PlayAlertSoundAsync`)
El sistema de alertas opera de forma desacoplada y continua (evaluándose tanto en `OnOptionsPollTimerElapsed` cada `500ms` bajo `lock (_dataLock)` como en `RenderHud`), con soporte para reproducción asíncrona segura en `ThreadPool.QueueUserWorkItem`, detección de flanco (*edge-triggered* con rearme automático), enfriamiento configurable (`AlertCooldownSeconds`), sonido de contingencia (*fallback*) y destello visual en el HUD (`EnableHudAlertFlash`):
- **Sonido de Contingencia (*Fallback*)**: Si no se selecciona un archivo `.wav` personalizado (`HudVelocityAlertCustomSound1/2` o `ConfluenceAlertCustomSound` vacíos o inexistentes), el sistema resuelve y reproduce el sonido nativo de Quantower (`Sounds\DefaultAlert.wav`) o `System.Media.SystemSounds.Asterisk` como fallback.
- **Trazabilidad en Logs**: Cada alerta disparada escribe un mensaje informativo en el registro de Quantower (`Core.Instance.Loggers.Log`).
- **Alerta Velocidad V1**: `EnableHudVelocityAlert1 && vol1Sum >= HudVelocityAlertThreshold1` (con rearme al caer el volumen bajo el 85% del umbral o expirar `AlertCooldownSeconds`).
- **Alerta Velocidad V2**: `EnableHudVelocityAlert2 && vol2Sum >= HudVelocityAlertThreshold2` (con rearme al caer el volumen bajo el 85% del umbral o expirar `AlertCooldownSeconds`).
- **Estado y Alerta de Confluencia con Histéresis (3 Métricas — SPEC-023)**:
  - Sea $T_{entry} = \text{ConfluenceThreshold} / 100.0$ (por defecto `0.80`).
  - Sea $T_{exit} = \min(\text{ConfluenceRetentionThreshold}, \text{ConfluenceThreshold} - 5) / 100.0$ (por defecto `0.70`).
  - Requiere datos reales de opciones (`hasOptionsData == true`).
  - **Confluencia Alcista (`isBullishOptionsConfluence`)**: Se activa si las 3 métricas (`KINETIC`, `DEX`, `VANNA`) de **cada activo con datos** (N × 3 ratios, SPEC-024) superan simultáneamente $\text{callRatio} \ge T_{entry}$, y se retiene activa mientras ninguna caiga por debajo de $T_{exit}$.
  - **Confluencia Bajista (`isBearishOptionsConfluence`)**: Se activa si todas esas métricas caen simultáneamente a $\text{callRatio} \le 1 - T_{entry}$, y se retiene activa mientras ninguna supere $1 - T_{exit}$.
  - **Disparo de Alerta**: Si `EnableConfluenceAlert` está activo, `(isBullishOptionsConfluence && deltaSum >= ConfluenceMinDelta)` o `(isBearishOptionsConfluence && deltaSum <= -ConfluenceMinDelta)`, y además `(!ConfluenceRequiresVolume || vol1Sum >= HudVelocityAlertThreshold1)`.
  - **Invalidación Inmediata por Cinta**: Si `deltaSum <= 0.0` durante confluencia alcista o `deltaSum >= 0.0` durante bajista, el fondo dinámico se apaga de inmediato.
- **Destello Visual en HUD**: Si `EnableHudAlertFlash == true`, las celdas V1/V2 resaltan con `"VOL 🔔 /"` en tono dorado durante `2.0s`, y el pie del HUD muestra centrado `"⚡ CONFLUENCIA ALCISTA ⚡"` o `"⚡ CONFLUENCIA BAJISTA ⚡"` durante `2.5s` sin ocultar el estado de conexión de TOS en la esquina derecha.

---

## 4. Motor de I/O, Concurrencia y Ciclo de Vida

### 4.1 Modelo de Hilos y Sincronización
El sistema coordina **5 contextos de ejecución concurrentes**:
1. **Hilo de Eventos de Datos de Quantower (`OnSymbolNewLast`)**: Recibe `Symbol.NewLast` y encola en `_tapeTicksQueue` bajo `lock (_dataLock)`.
2. **Hilo de Timer de Muestreo (`_optionsPollTimer` -> `OnOptionsPollTimerElapsed`, cada `500ms`)**: Lee `TosRtdClient.Values` (`ConcurrentDictionary`), gestiona suscripciones RTD y encola en `_optionsSnapshotsQueue` bajo `lock (_dataLock)`.
3. **Hilo de Renderizado de Quantower (`OnPaintChart` / Mouse Events)**: Purga y lee `_tapeTicksQueue` y `_optionsSnapshotsQueue` bajo `lock (_dataLock)` y dibuja en el `Graphics` del gráfico.
4. **Hilo STA de Ventana Flotante (`_floatingHudThread`)**: Creado en `StartFloatingHud()` bajo `lock (s_FloatingHudGlobalLock)` con `ApartmentState.STA` e `IsBackground = true`. Ejecuta `Application.Run(new ApplicationContext(form))` con su propio `System.Windows.Forms.Timer` de `50ms` (`20 FPS`) que invoca `PaintHudFloating` -> `RenderHud(..., isFloating: true)`.
5. **Hilo STA Compartido COM RTD (`TOS_RTD_SHARED_COM` / `ComThreadLoop`)**: Único por `AppDomain` (`AppDomain.CurrentDomain.GetData("TOS_RTD_ENGINE_DICT")`), con `ApartmentState.STA`, bucle continuo de resiliencia (reconexión cada `2000ms` vía `TryConnectServer` si TOS no está disponible o cae en ejecución), sondeo activo de `_rtdServer.Heartbeat()` cada `3.0s`, watchdog de inactividad de flujo de datos (desconexión y re-suscripción automática si transcurren más de `30s` sin datos teniendo tópicos suscritos, protegiendo ante reconexiones de internet silenciosas de TOS), detección de caídas RPC (`0x800706BA` / `0x80010108` o 3 fallos consecutivos), limpieza segura de instancias COM (`CleanUpServerObject`), re-suscripción automática de todos los tópicos activos (`RequeueAllActiveSubscriptions`), bombeo `Application.DoEvents()`, procesamiento de hasta 100 desuscripciones (`_unsubscribeQueue` -> `UnsubscribeTopicInternal`) y 100 suscripciones (`_subscribeQueue` -> `SubscribeTopicInternal`) por iteración e invocación de `_rtdServer.RefreshData(ref topicCount)` (`RefreshRtdTopics`).

### 4.2 Ciclo de Vida y Resiliencia (`OnInit` / `OnUpdate` / `OnClear` / `Dispose`)
Para evitar la pérdida de telemetría y el cierre involuntario del HUD flotante cuando Quantower recarga datos tras una pérdida/reconexión de red (donde Quantower invoca `OnClear()` pero **nunca** re-invoca `OnInit()`), el sistema implementa una arquitectura desacoplada de ciclo de vida (SPEC-012):
- **`EnsureIndicatorHealthy()`**:
  - Guardia periódica invocada desde `OnInit()`, `OnUpdate(UpdateArgs args)`, `OnPaintChart()`, `OnClear()` y desde el timer de `FloatingHudForm` (`50ms`).
  - **SPEC-019**: los enganches ligeros (ratón y cinta) corren primero, bajo `_hookLock`, **fuera** del `_healthLock` pesado (RTD / ventana flotante).
  - Resuelve el símbolo activo mediante `GetActiveSymbol()` con este orden: `Symbol` → `HistoricalData?.Symbol` → `CurrentChart.Instrument` (propiedad pública del gráfico concreto, leída por reflexión; no está en `IChart`) → último símbolo recordado (`_lastKnownSymbol`). Mantiene seguimiento por referencia (`_subscribedSymbol`). Si cambia la instancia del símbolo (reconexión, `OnClear` o cambio de instrumento del gráfico), desuscribe la anterior y suscribe la nueva a `NewLast` (`EnsureTapeHooked` → `HookTape`); si cambia el **nombre** del instrumento vacía `_tapeTicksQueue`.
  - Watchdog: sin `NewLast` durante 15 s (mínimo 10 s entre intentos) vuelve a enganchar `NewLast` sobre el símbolo activo. **Nunca** se usa `Core.Instance.GetSymbol(...)` (devuelve instancias de catálogo sin suscripción de cotizaciones).
  - Respaldo: `UpdateType = OnTick` y `OnUpdate(NewTick)` encola una estimación (`TryIngestFallbackTick`) solo si `NewLast` lleva más de 3 s mudo.
  - Preserva el nombre del instrumento en `_lastKnownSymbolName` para evitar que el footer del HUD quede con texto huérfano (`→ SPX`).
  - Si `FloatingHud == true`, verifica si la ventana existe y sigue viva; de lo contrario la reconstruye (`StartFloatingHud`), y si está viva sincroniza la referencia del indicador (`SetIndicator(this)`).
  - Si `ShowOptionsRow == true`, verifica que el timer `_optionsPollTimer` esté instanciado y corriendo, y que el cliente RTD `_rtdClient` esté conectado y activo.
- **`OnInit()`**:
  - Restaura `_customHudX` / `_customHudY` si `CustomHudX >= 0` / `CustomHudY >= 0`.
  - El enganche de ratón ya no vive aquí: `EnsureChartMouseHooked()` (idempotente, en cada ciclo de `EnsureIndicatorHealthy`) suscribe `MouseDown`, `MouseMove`, `MouseUp` al gráfico actual y desengancha el anterior (SPEC-019).
  - Invoca `EnsureIndicatorHealthy()` para arrancar cinta, opciones y ventana flotante de manera unificada.
- **`OnUpdate(UpdateArgs args)`**:
  - Invocado por Quantower en cada actualización de barra o tick histórico/realtime; ejecuta `EnsureIndicatorHealthy()`.
- **`OnClear()`**:
  - Responsabilidad acotada: vacía `_tapeTicksQueue` y `_optionsSnapshotsQueue` bajo `lock (_dataLock)`.
  - Resetea banderas transitorias de baseline (`_isChainBaselineEstablished = false`, `_chainSubscribedTimeUtc = DateTime.MinValue`).
  - **No destruye** la ventana flotante ni el timer ni el cliente RTD.
  - Invoca `base.OnClear()` y `EnsureIndicatorHealthy()`.
- **`Dispose()`**:
  - **SPEC-019 — Quantower llama `Dispose()` en recargas (cambio de timeframe/símbolo) y sigue usando la misma instancia** (`OnClear` → `Dispose` → `OnPaintChart` posteriores, sin `OnInit`). Tras `base.Dispose()`, `Symbol` y `HistoricalData` quedan en `null`. Por eso `Dispose` no puede ser terminal: el estado se reconstruye de forma idempotente desde `EnsureIndicatorHealthy()`. Ver [`019-tape-recovery-after-reload-and-network-loss.spec.md`](019-tape-recovery-after-reload-and-network-loss.spec.md).
  - Se ejecuta también cuando el usuario elimina el indicador del gráfico.
  - Detiene y cierra definitivamente la ventana flotante (`StopFloatingHud()`, `FloatingHudForm.CloseAllFormsForIndicator(this)`).
  - Desuscribe `MouseDown`, `MouseMove`, `MouseUp` del gráfico enganchado (`_hookedChart`) y `NewLast -= OnSymbolNewLast`.
  - Detiene y libera `_optionsPollTimer` (`Stop()` + `Dispose()`).
  - Libera `_rtdClient?.Dispose()`.
  - Anula variables y llama a `base.Dispose()`.

---

## 5. Pipeline de Renderizado y Modos de Salida del HUD

### 5.1 Dimensionamiento y Posicionamiento (`RenderHud`)
- **Escala**: `scale = (float)HudScale`.
- **Ancho**: `hudWidth = HudWidth * scale`.
- **Alto (SPEC-024)**: `baseHudHeight = ComputeBaseHudHeight(scale, N)` = `HudHeight / 2 * scale` (fila de cinta) y, si `ShowOptionsRow`, `+ (24 + 26 * N) * scale` (encabezado de matriz + una fila por activo configurado). Se añade la barra de pie de página (`footerHeight = 28f * scale`), resultando en `hudHeight = baseHudHeight + footerHeight`. `FloatingHudForm.UpdateSize` usa `ComputeFloatingClientHeight()` para crecer o encogerse con N.
- **Coordenadas `(hudX, hudY)`**:
  - Si `isFloating == true`: `(0, 0)` relativo al área cliente de `FloatingHudForm` (cuyo alto `ClientSize.Height` incluye `footerHeight`).
  - Si tiene posición manual arrastrada (`_customHudX` / `_customHudY`): acotada dentro de los límites de `chartBounds` (`Math.Max(chartBounds.Left, Math.Min(..., chartBounds.Right - hudWidth))`).
  - Por defecto (Auto): acotada dentro de `chartBounds` mediante `hudX = Math.Max(chartBounds.Left, Math.Min((chartBounds.Right - HudMarginX) - hudWidth, chartBounds.Right - hudWidth))` y `hudY = Math.Max(chartBounds.Top, Math.Min((chartBounds.Bottom - HudMarginY) - hudHeight, chartBounds.Bottom - hudHeight))`.

### 5.2 Capas Gráficas GDI+ del HUD
1. **Fondo Redondeado y Modo Camaleón**:
   - Ruta redondeada con radio `8 * scale` (`CreateRoundedRectPath`).
   - Si `EnableDynamicBackground == true`: cuando hay confluencia alcista (`isBullishOptionsConfluence && deltaSum > 0`), mezcla `40% HudBgColor + 60% AskColor`; cuando hay confluencia bajista (`isBearishOptionsConfluence && deltaSum < 0`), mezcla `40% HudBgColor + 60% BidColor`.
   - Relleno sólido con opacidad `alpha = (int)(255 * (HudOpacity / 100f))` + `LinearGradientBrush` vertical suave (`30 * (HudOpacity / 100f)`) del color direccional del Delta (`AskColor`, `BidColor` o `Color.Gray`).
2. **Borde y Separadores**:
   - Borde en ambos modos (gráfico y ventana flotante): en reposo es de `1.5px` con `BorderColor` por defecto `#ADADAD` (`Color.FromArgb(173, 173, 173)` con `alpha = 150 * (HudOpacity / 100f)`), y durante clic/arrastre (`_isDraggingHud`) sube a `2px` iluminándose en color plomo (`Color.FromArgb(220, 160, 165, 175)`). En modo flotante el contorno se traza con margen interno de `1px` para evitar recorte por `Form.Region`.
   - 2 divisores verticales (`colWidth = hudWidth / 3f`) terminando en `hudY + baseHudHeight - 5f * scale`, 1 divisor horizontal central si `ShowOptionsRow == true`, y 1 divisor horizontal superior del footer en `hudY + baseHudHeight`.
3. **Tipografía Adaptativa (`DrawAutoFitText`)**:
   - Fuentes `"Segoe UI"` escaladas proporcionalmente. Si el texto del valor supera el ancho de la celda (`maxValueWidth`), `DrawAutoFitText` reduce iterativamente el tamaño de fuente en pasos de `1f * scale` (hasta un mínimo de `8f * scale`), liberando cada `Font` intermedia con `font.Dispose()`.
4. **Celdas de Datos (Cinta 3 Columnas + Matriz Multiactivo — SPEC-023/SPEC-024)**:
   - Fila de cinta: `DELTA / {int}s`, `VOL / {int}s`, `VOL / {int2}s` (3 columnas `hudWidth / 3f`).
   - Encabezado de matriz (`24 * scale`): símbolo del gráfico (columna de nombre, `20 %` del ancho) y `KINETIC / {int}s`, `DEX / {int}s`, `VANNA / {int}s` (3 columnas iguales).
   - Una fila por activo (`26 * scale`): nombre del activo y 3 celdas con **solo el porcentaje del bando dominante** (`AskColor` si domina Call, `BidColor` si domina Put, `DarkGray` si 50 %; `--` si no hay flujo; sufijo `⚡` si hay pico).
5. **Barra de Estado Inferior (Footer Status Bar - SPEC-008)**:
   - **Izquierda (SPEC-024)**: barra de progreso de **% de confluencia general** (mitad izquierda): bando dominante CALLS si el promedio de `callRatio` de las métricas con flujo es `>= 0.5` (si no PUTS); el porcentaje es la participación media del bando dominante, pintado `0..100 %` con `AskColor`/`BidColor` y texto `{pct}% CALLS|PUTS` (o `⚡ CONFLUENCIA ALCISTA|BAJISTA ⚡` durante el destello). Con `ShowOptionsRow == false` muestra `{ChartSymbol} · Tape Only`.
   - **Derecha**: Salud TOS RTD: `● TOS ({TopicCount} top) · {sec:0.0}s` (Verde esmeralda), `▲ TOS ({TopicCount} top) · {sec:0}s` (Ámbar si > 45s), `● Syncing strikes...` (Naranja si suscribiendo), u `○ Reconnecting (2s)...` (Rojo si caído).
   - **Base**: Barrita inferior direccional de Delta (`2f * scale`).
   - **Fila 1 (Cinta)**: `DELTA / {HudDeltaInterval}s`, `VOL / {HudVelocityInterval}s`, `VOL / {HudVelocityInterval2}s`.
   - **Matriz (si `ShowOptionsRow`)**: encabezado `KINETIC / {KineticIntervalSeconds}s`, `DEX / {DexIntervalSeconds}s`, `VANNA / {VannaIntervalSeconds}s` y una fila por activo configurado.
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

Definidos en [`VelocityHubIndicator.cs`](../VelocityHubIndicator.cs) y organizados en **6 bloques visuales** mediante `SettingItemSeparatorGroup`:

| Bloque (`SeparatorGroup`) | Texto en UI | Propiedad C# | `SortIndex` | Tipo | Valor por Defecto | Notas |
| :--- | :--- | :--- | :---: | :--- | :--- | :--- |
| `1. General y Modo del HUD` | `Mostrar Fila Opciones (0DTE Flow)` | `ShowOptionsRow` | `11` | `bool` | `true` | Activa cliente RTD y 2da fila |
| `1. General y Modo del HUD` | `Modo Flotante (Fuera del Gráfico)` | `FloatingHud` | `12` | `bool` | `false` | Lanza/detiene `FloatingHudForm` |
| `1. General y Modo del HUD` | `Flotante Siempre Visible (TopMost)` | `FloatingHudTopMost` | `13` | `bool` | `true` | Actualiza `TopMost` en vivo |
| `2. Flujo de Cinta (Fila 1)` | `Intervalo Delta (s)` | `HudDeltaInterval` | `20` | `int` | `5` | Ventana Delta cinta (s) |
| `2. Flujo de Cinta (Fila 1)` | `Intervalo Velocity 1 (s)` | `HudVelocityInterval` | `21` | `int` | `15` | Ventana Volumen 1 (s) |
| `2. Flujo de Cinta (Fila 1)` | `Intervalo Velocity 2 (s)` | `HudVelocityInterval2` | `22` | `int` | `60` | Ventana Volumen 2 (s) |
| `3. Opciones 0DTE (Fila 2)` | `Símbolo Subyacente` | `GexUnderlying` | `50` | `string` | `"SPX"` | Activo 1 (preset de `InstrumentPreset`) |
| `3. Opciones 0DTE (Fila 2)` | `Activo 2 (opcional)` | `GexUnderlying2` | `55` | `string` | `"QQQ"` | Vacío = sin fila (SPEC-024) |
| `3. Opciones 0DTE (Fila 2)` | `Activo 3 (opcional)` | `GexUnderlying3` | `56` | `string` | `"SPY"` | Vacío = sin fila (SPEC-024) |
| `3. Opciones 0DTE (Fila 2)` | `Activo 4 (opcional)` | `GexUnderlying4` | `57` | `string` | `""` | Vacío = sin fila (SPEC-024) |
| `3. Opciones 0DTE (Fila 2)` | `Intervalo KINETIC (s)` | `KineticIntervalSeconds` | `51` | `int` | `15` | Ventana KINETIC (s) |
| `3. Opciones 0DTE (Fila 2)` | `Intervalo DEX (s)` | `DexIntervalSeconds` | `53` | `int` | `15` | Ventana DEX (s) |
| `3. Opciones 0DTE (Fila 2)` | `Intervalo VANNA (s)` | `VannaIntervalSeconds` | `54` | `int` | `15` | Ventana VANNA (s) |
| `4. Alertas y Sonido` | `V1: Habilitar Alerta` | `EnableHudVelocityAlert1` | `70` | `bool` | `false` | Alerta sonora V1 |
| `4. Alertas y Sonido` | `V1: Umbral de Volumen` | `HudVelocityAlertThreshold1` | `71` | `int` | `5000` | Umbral Vol 1 |
| `4. Alertas y Sonido` | `V1: Archivo de Sonido (.wav)` | `HudVelocityAlertCustomSound1` | `72` | `SettingItemFile` | `""` | Selector único `.wav` |
| `4. Alertas y Sonido` | `V2: Habilitar Alerta` | `EnableHudVelocityAlert2` | `80` | `bool` | `false` | Alerta sonora V2 |
| `4. Alertas y Sonido` | `V2: Umbral de Volumen` | `HudVelocityAlertThreshold2` | `81` | `int` | `15000` | Umbral Vol 2 |
| `4. Alertas y Sonido` | `V2: Archivo de Sonido (.wav)` | `HudVelocityAlertCustomSound2` | `82` | `SettingItemFile` | `""` | Selector único `.wav` |
| `4. Alertas y Sonido` | `Confluencia: Habilitar Alerta` | `EnableConfluenceAlert` | `90` | `bool` | `false` | Alerta de confluencia |
| `4. Alertas y Sonido` | `Confluencia: % Mínimo de Flujo` | `ConfluenceThreshold` | `91` | `int` | `80` | Porcentaje gatillo de entrada `0..100` |
| `4. Alertas y Sonido` | `Confluencia: % Retención (Banda)` | `ConfluenceRetentionThreshold` | `92` | `int` | `70` | Banda de histéresis `60..75` (paso `5`) |
| `4. Alertas y Sonido` | `Confluencia: Delta Mínimo` | `ConfluenceMinDelta` | `93` | `int` | `200` | Delta mínimo requerido |
| `4. Alertas y Sonido` | `Confluencia: Exigir Alto Vol V1` | `ConfluenceRequiresVolume` | `94` | `bool` | `true` | Exige `Vol1 >= Threshold1` |
| `4. Alertas y Sonido` | `Confluencia: Archivo de Sonido (.wav)` | `ConfluenceAlertCustomSound` | `95` | `SettingItemFile` | `""` | Selector único `.wav` |
| `4. Alertas y Sonido` | `Alertas: Cooldown (s)` | `AlertCooldownSeconds` | `96` | `int` | `5` | Enfriamiento entre alertas (s) |
| `4. Alertas y Sonido` | `Alertas: Destello Visual en HUD` | `EnableHudAlertFlash` | `97` | `bool` | `true` | Resalte dorado y 🔔 temporal |
| `4. Tamaño y Posición del HUD` | `Escala` | `HudScale` | `110` | `double` | `0.70` | Rango `0.50` a `1.00` (paso `0.05`) |
| `4. Tamaño y Posición del HUD` | `Ancho (Px)` | `HudWidth` | `111` | `int` | `480` | Ancho base en píxeles |
| `4. Tamaño y Posición del HUD` | `Alto (Px)` | `HudHeight` | `112` | `int` | `150` | Alto base: la fila de cinta mide `HudHeight / 2`; la matriz suma `24 + 26 × N` activos (× escala) |
| `4. Tamaño y Posición del HUD` | `Opacidad (0-100)` | `HudOpacity` | `113` | `int` | `85` | Rango `0.0` a `100.0` (paso `5.0`) |
| `4. Tamaño y Posición del HUD` | `Margen X (Derecha)` | `HudMarginX` | `114` | `int` | `450` | Margen derecho en modo auto |
| `4. Tamaño y Posición del HUD` | `Margen Y (Abajo)` | `HudMarginY` | `115` | `int` | `290` | Margen inferior en modo auto |
| `5. Colores y Tema Visual` | `Fondo Dinámico (Camaleón)` | `EnableDynamicBackground` | `130` | `bool` | `true` | Tiñe el fondo en confluencia |
| `5. Colores y Tema Visual` | `Color Fondo Base` | `HudBgColor` | `131` | `Color` | `ARGB(220, 12, 14, 18)` | Fondo oscuro base |
| `5. Colores y Tema Visual` | `Color Borde` | `BorderColor` | `132` | `Color` | `#ADADAD` (`RGB(173, 173, 173)`) | Borde del HUD (`1.5px` reposo / `2px` arrastre) |
| `6. Colores y Tema Visual` | `Color Separadores` | `SeparatorColor` | `133` | `Color` | `RGB(255, 255, 255)` | Líneas divisoras |
| `6. Colores y Tema Visual` | `Color Positivo (Ask)` | `AskColor` | `134` | `Color` | `ARGB(190, 0, 150, 255)` | Azul alcista |
| `6. Colores y Tema Visual` | `Color Negativo (Bid)` | `BidColor` | `135` | `Color` | `ARGB(190, 255, 50, 50)` | Rojo bajista |
| `6. Colores y Tema Visual` | `Color Texto Vol 1` | `Vol1Color` | `136` | `Color` | `Color.White` | Texto V1 |
| `6. Colores y Tema Visual` | `Color Texto Vol 2` | `Vol2Color` | `137` | `Color` | `RGB(255, 200, 50)` | Texto V2 (Amarillo) |
| `6. Colores y Tema Visual` | `Color Etiquetas (Ej: DELTA)` | `LabelColor` | `139` | `Color` | `Color.DarkGray` | Etiquetas de celda |
| `6. Colores y Tema Visual` | `Color Tiempos (Ej: 60s)` | `TimeColor` | `140` | `Color` | `Color.WhiteSmoke` | Sufijos de tiempo |
| *(Oculto / Persistencia)* | `CustomHudX`, `CustomHudY`, `FloatingHudX`, `FloatingHudY` | — | — | `int` | `-1` | Serializados con `VisibilityMode.Hidden` |

---

## 7. Reglas de Compilación y Despliegue (Speed Kit)

Definidas en [`VelocityHubIndicator.csproj`](../VelocityHubIndicator.csproj):
1. **Target Framework y Referencias**:
   - `<TargetFramework>net8.0-windows7.0</TargetFramework>`, `<UseWindowsForms>true</UseWindowsForms>`, `<DisableImplicitFrameworkReferences>true</DisableImplicitFrameworkReferences>`, `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>`.
   - Referencias explícitas con `<Private>false</Private>` hacia `C:\Program Files\dotnet\shared\Microsoft.NETCore.App\10.0.13\*.dll`, `C:\Program Files\dotnet\shared\Microsoft.WindowsDesktop.App\10.0.13\*.dll` y `C:\AMP Quantower\TradingPlatform\v1.146.7\bin\TradingPlatform.BusinessLayer.dll`.
2. **Artefacto de Salida**:
   - `<AssemblyName>VelocityHubSG</AssemblyName>` $\to$ genera `bin\<Configuration>\net8.0-windows7.0\VelocityHubSG.dll`.
3. **Target Post-Build (`CopyToQuantower`)**:
   - Copia **exclusivamente** `$(TargetPath)` (`VelocityHubSG.dll`) hacia `C:\AMP Quantower\Settings\Scripts\Indicators` sin arrastrar archivos `.pdb`, `.deps.json` ni DLLs del framework.

---

## 8. Notas de Deuda Técnica Conocida (`[POR CONFIRMAR]` / Futuras Specs Nivel 2)

Los siguientes comportamientos existen en la línea base actual y se preservan tal cual hasta que se aborden mediante Specs individuales de Nivel 2:
- **Purga de `_optionsSnapshotsQueue` dependiente del renderizado**: La cola de instantáneas de opciones (`_optionsSnapshotsQueue`) se desencola dentro de `RenderHud` (cuando `ShowHud == true`).
- **Reactividad al cambiar `GexUnderlying` o `ShowOptionsRow` en caliente**: La inicialización del cliente RTD y del timer `_optionsPollTimer` ocurre en `OnInit()`.
