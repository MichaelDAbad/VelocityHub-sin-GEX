# SPEC-001: Línea Base Arquitectónica — Monitor de Velocidad de Cinta, Flujo de Opciones 0DTE, HUD Flotante y Cliente RTD Compartido

- **Estado**: `VERIFICADA`
- **Fecha**: 2026-11-01
- **Autor / Arquitecto**: Equipo de Arquitectura Cuantitativa
- **Archivos Afectados**:
  - [`VelocityHubIndicator.cs`](../VelocityHubIndicator.cs)
  - [`FloatingHudForm.cs`](../FloatingHudForm.cs)
  - [`TosRtdClient.cs`](../TosRtdClient.cs)
  - [`RtdUpdateSink.cs`](../RtdUpdateSink.cs)
  - [`IRTDUpdateEvent.cs`](../IRTDUpdateEvent.cs)
  - [`OptionSymbolBuilder.cs`](../OptionSymbolBuilder.cs)
  - [`InstrumentPreset.cs`](../InstrumentPreset.cs)
  - [`OptionContract.cs`](../OptionContract.cs)
  - [`OptionType.cs`](../OptionType.cs)
  - [`TopicInfo.cs`](../TopicInfo.cs)
  - [`VelocityHubIndicator.csproj`](../VelocityHubIndicator.csproj)

---

## 1. Intención de Negocio (Agile / Propósito)

### Problema o Necesidad
Los operadores intradía de futuros e índices en Quantower necesitan medir simultáneamente la velocidad real de ejecución en la cinta (*Tape Velocity* y *Delta* agresor) y la aceleración del flujo institucional de opciones 0DTE (`KINETIC`, `GEX`, `DEX`, `VANNA`) obtenida desde ThinkOrSwim (`Tos.RTD`), con alertas audibles de picos de volumen y confluencia direccional, pudiendo visualizar el panel HUD tanto dentro del gráfico como en una ventana flotante independiente (`TopMost`) fuera de Quantower.

### Historia de Usuario
> **Como** trader cuantitativo / usuario de `VelocityHub-vX` en Quantower,  
> **quiero** visualizar en tiempo real el Delta y volumen por ventanas de tiempo junto con el flujo neto Call/Put de opciones 0DTE (`KINETIC`, `GEX`, `DEX`, `VANNA`), picos de aceleración (`⚡`) y alertas sonoras de confluencia en un HUD acoplado o flotante,  
> **para** detectar desequilibrios agresivos entre cinta y opciones sin latencia ni bloqueos en la interfaz de trading.

---

## 2. Comportamiento Esperado (BDD - Escenarios de Negocio)

### Escenario 1: Cálculo en tiempo real de velocidad de cinta, métricas 0DTE y detección de confluencia
- **Dado (Given)** que `VelocityHubIndicator` está inicializado en un gráfico con `ShowHud = true`, `ShowOptionsRow = true` y `GexUnderlying = "NDX"`,
- **Cuando (When)** ingresan transacciones por `Symbol.NewLast` (`m_A_156`) y el timer de `500ms` (`m_A_155`) lee las cotizaciones RTD de los 31 strikes (`ATM ± 15`) desde `TosRtdClient`,
- **Entonces (Then)** el indicador acumula el Delta y los volúmenes en sus ventanas configuradas (`HudDeltaInterval`, `HudVelocityInterval`, `HudVelocityInterval2`, `HudAvgVolMinutes`), calcula las diferencias de flujo Call/Put para `KINETIC`, `GEX`, `DEX` y `VANNA`, marca con `" ⚡"` toda métrica cuyo flujo supere `1.15×` su EMA (`0.1`/`0.9`), tiñe el fondo si hay confluencia (`EnableDynamicBackground`) y dispara las alertas `.wav` en el `ThreadPool` respetando el *cooldown* de `1.0s`.

### Escenario 2: Resiliencia ante desconexión RTD, datos sin volumen y conmutación del HUD flotante
- **Dado (Given)** que el servidor `Tos.RTD` no está disponible o devuelve volumen `0` en la ventana de tiempo, o el usuario activa/desactiva el modo flotante (`FloatingHud`) o cierra el indicador (`OnClear`),
- **Cuando (When)** se ejecuta el ciclo de muestreo de `500ms`, el pintado del HUD (`m_A_159`) o la descarga del indicador,
- **Entonces (Then)** las celdas de opciones muestran `"NO VOL"` (naranja) si no hay datos previos o `"FLAT"` (gris) si el diferencial en la ventana es cero, `FloatingHudForm` se crea o destruye en su propio hilo `ApartmentState.STA` usando `InvokeRequired`/`BeginInvoke` sin cruzar hilos de UI, y `OnClear()` libera limpiamente el timer, los eventos, la ventana flotante y las suscripciones COM.

---

## 3. Plano Técnico (SDD - Contrato para la IA)

### 3.1 Componentes y Estructuras de Datos
- **Parámetros de Entrada (`[InputParameter]`)**:
  - 41 parámetros organizados en 4 grupos (`1. HUD`, `2. Alertas`, `3. Visual`, `4. Opciones`) más 3 selectores de archivo `.wav` (`SettingItemFile`) en `Settings`, documentados íntegramente en la Sección 6 de [`specs/SYSTEM_SPEC.md`](SYSTEM_SPEC.md).
- **Modelos y Campos Internos**:
  - `f_A_141` (`Queue<Tuple<DateTime, double, double>>`): Cola de ticks de cinta protegida por `lock (f_A_142)`.
  - `f_A_153` (`Queue<NestedType_82>`): Cola de instantáneas de opciones cada `500ms` protegida por `lock (f_A_142)`.
  - `FloatingHudForm`: Formulario WinForms sin bordes ejecutado en hilo STA dedicado (`f_FloatingHudThread`), sincronizado con `s_FloatingHudGlobalLock` y `s_FormsLock`.
  - `TosRtdClient`: Motor COM STA compartido en `AppDomain` (`TOS_RTD_ENGINE_DICT`) con diccionario concurrente `Values` y conteo de referencias `f_A_56`.
- **Fórmulas / Algoritmos Exactos**:
  - Histéresis ATM: retención a `<= 0.75 * StrikeInterval` y re-suscripción a `> 0.65 * StrikeInterval` para 31 strikes (`i = -15..15`).
  - `KINETIC`: ponderación por spread armónico con filtro `< 20000000.0`.
  - `GEX`: `vol * |gamma| * S^2 * 0.01 * mult` (fallback `gamma = 0.001`).
  - `DEX`: `vol * |delta| * S * 0.01 * mult`.
  - `VANNA`: `(vol * |delta| * 0.01) * S * 0.01 * mult`.
  - EMA de línea base: `0.1 * actual + 0.9 * previo`; indicador de pico `" ⚡"` cuando `total > ema * 1.15`.

### 3.2 Límites Arquitectónicos e Invariantes
- [x] **Cero dependencias externas**: No se añaden paquetes NuGet (`<PackageReference>`) en `VelocityHubIndicator.csproj`.
- [x] **Sincronización de colas en tiempo real**: Toda lectura/escritura en `f_A_141` (ticks) y `f_A_153` (muestras de opciones) se realiza dentro de `lock (f_A_142)`.
- [x] **Seguridad STA y Cross-Thread en HUD Flotante**: `FloatingHudForm` mantiene hilo `ApartmentState.STA`, `BackColor` con `Alpha == 255` e invocaciones seguras vía `InvokeRequired` / `BeginInvoke`.
- [x] **Seguridad GDI+ y limpieza en `OnClear`**: Todos los recursos `Pen`, `Brush`, `Font`, `GraphicsPath` se liberan con `using` / `Dispose()`, y `OnClear()` libera timers, eventos, formularios flotantes y cliente RTD.
- [x] **Invariantes cuantitativas y COM RTD**: Se preservan la histéresis ATM (`0.75` / `0.65`), las fórmulas de `KINETIC`/`GEX`/`DEX`/`VANNA` con EMA (`0.1`/`0.9`) y el motor compartido `TOS_RTD_ENGINE_DICT` en `TosRtdClient`.

---

## 4. Criterios de Aceptación y Validación (TDD / Verificación)

- [x] CA-01: el validador termina con código 0 (0 errores de compilación, 0 violaciones de guardrails)
- [x] CA-02: el artefacto se genera/despliega en la ruta esperada (`C:\AMP Quantower\Settings\Scripts\Indicators\VelocityHub-vX.dll`)
- [x] CA-03: criterio funcional verificable del Escenario 1 (cálculo de cinta, 4 métricas de opciones 0DTE, EMA `0.1`/`0.9`, picos `1.15x` y alertas en `ThreadPool`)
- [x] CA-04: criterio de resiliencia verificable del Escenario 2 (estados `NO VOL`/`FLAT`, aislamiento STA del HUD flotante y liberación completa en `OnClear`)

