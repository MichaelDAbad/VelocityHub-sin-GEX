# SPEC-004: Desofuscación Semántica Integral de `VelocityHubIndicator.cs` y `FloatingHudForm.cs`

- **Estado**: `VERIFICADA`
- **Fecha**: 2026-11-01
- **Autor / Arquitecto**: Equipo de Arquitectura Cuantitativa
- **Archivos Afectados**:
  - [`VelocityHubIndicator.cs`](../VelocityHubIndicator.cs)
  - [`FloatingHudForm.cs`](../FloatingHudForm.cs)
  - [`AGENTS.md`](../AGENTS.md)
  - [`.agents/skills/sdd-workflow/SKILL.md`](../.agents/skills/sdd-workflow/SKILL.md)
  - [`specs/SYSTEM_SPEC.md`](SYSTEM_SPEC.md)
  - [`specs/TEMPLATE_SPEC.md`](TEMPLATE_SPEC.md)
  - [`scripts/validate-spec.ps1`](../scripts/validate-spec.ps1)

---

## 1. Intención de Negocio (Agile / Propósito)

### Problema o Necesidad
[`VelocityHubIndicator.cs`](../VelocityHubIndicator.cs) contiene la totalidad de la lógica cuantitativa, ingesta de cinta, muestreo RTD de opciones 0DTE, alertas y renderizado GDI+ del HUD, pero aún conserva clases sintéticas decompiladas (`NestedType_82`, `NestedType_90`, `NestedType_96`, `NestedType_105`), 35 campos respaldados con `[CompilerGenerated]` (`f_a_110`, `B..I`, `f_A_111..f_e_140`), campos de estado ofuscados (`f_A_141..f_A_154`) y métodos ofuscados (`m_A_155..m_a_164`). Esto genera advertencias `CS0649` y dificulta cualquier evolución futura del indicador.

### Historia de Usuario
> **Como** arquitecto / desarrollador de `VelocityHub-vX`,  
> **quiero** eliminar todas las clases sintéticas del compilador en `VelocityHubIndicator.cs`, convertir los campos respaldados con `[CompilerGenerated]` en auto-propiedades limpias y renombrar todos los tipos, campos, métodos y variables locales a identificadores semánticos del dominio cuantitativo,  
> **para** contar con un código 100% legible, libre de artefactos de decompilación y gobernado por guardrails SDD actualizados.

---

## 2. Comportamiento Esperado (BDD - Escenarios de Negocio)

### Escenario 1: Equivalencia exacta en ingesta de cinta, muestreo 0DTE, renderizado del HUD y alertas
- **Dado (Given)** que `VelocityHubIndicator` está activo en un gráfico de Quantower en modo gráfico o modo ventana flotante (`FloatingHudForm`),
- **Cuando (When)** se procesan ticks en `OnSymbolNewLast` (antes `m_A_156`), se muestrea la cadena de 31 strikes en `OnOptionsPollTimerElapsed` (antes `m_A_155`) y se pinta el HUD en `RenderHud` (antes `m_A_159`),
- **Entonces (Then)** todas las métricas de cinta (`DELTA`, `VOL V1`, `VOL V2`, `VOL m`), las 4 métricas de opciones (`KINETIC`, `GEX`, `DEX`, `VANNA`), las EMAs (`0.1`/`0.9`), los picos (`1.15x` con `" ⚡"`), el fondo camaleón y las alertas `.wav` en `ThreadPool` se comportan exactamente igual que en la línea base.

### Escenario 2: Sincronización multihilo bajo `_dataLock` y limpieza en `OnClear`
- **Dado (Given)** que múltiples hilos acceden concurrentemente a `_tapeTicksQueue` (antes `f_A_141`) y `_optionsSnapshotsQueue` (antes `f_A_153`),
- **Cuando (When)** ocurren eventos `Symbol.NewLast`, ticks del timer `_optionsPollTimer`, ciclos de `RenderHud` o la descarga en `OnClear()`,
- **Entonces (Then)** los 4 puntos de acceso se sincronizan mediante `lock (_dataLock)` (antes `f_A_142`) y `OnClear()` libera todos los recursos sin excepciones ni fugas.

---

## 3. Plano Técnico (SDD - Contrato para la IA)

### 3.1 Componentes y Estructuras de Datos
- **Parámetros de Entrada (`[InputParameter]`)**:
  - Se conservan intactos los nombres públicos de las 41 propiedades, sus atributos `[InputParameter]`, orden, rangos y valores por defecto, reemplazando los campos privados `[CompilerGenerated]` por auto-propiedades con inicializador (excepto `ShowHud`, `FloatingHud` y `FloatingHudTopMost` que mantienen su lógica reactiva en el `setter`).
- **Eliminación de Clases Sintéticas Decompiladas**:
  - Se eliminan `NestedType_90`, `NestedType_96` y `NestedType_105`.
  - La función de formateo/color de celda de opciones `NestedType_96.m_A_104` pasa a ser el método privado `FormatOptionMetricCell(double callFlow, double putFlow, bool hasData, double emaBaseline)`.
- **Renombramiento del Modelo de Instantánea (`NestedType_82` $\to$ `OptionsMetricSnapshot`)**:
  - `A` $\to$ `TimestampUtc` (`DateTime`)
  - `f_A_83` / `f_a_84` $\to$ `KineticCall` / `KineticPut` (`double`)
  - `B` / `f_b_85` $\to$ `GexCall` / `GexPut` (`double`)
  - `C` / `f_c_86` $\to$ `DexCall` / `DexPut` (`double`)
  - `D` / `f_d_87` $\to$ `VannaCall` / `VannaPut` (`double`)
  - `E` $\to$ `KineticEma` (`double`)
  - `f_e_88` $\to$ `GexEma` (`double`)
  - `F` $\to$ `DexEma` (`double`)
  - `f_f_89` $\to$ `VannaEma` (`double`)
- **Renombramiento de Campos Internos de Estado y Sincronización**:
  - `f_HudBounds` $\to$ `_hudBounds`
  - `f_IsDraggingHud` $\to$ `_isDraggingHud`
  - `f_DragOffset` $\to$ `_dragOffset`
  - `f_DragStartPos` $\to$ `_dragStartPos`
  - `f_HasMovedDragging` $\to$ `_hasMovedDragging`
  - `f_LastHudClickTime` $\to$ `_lastHudClickTime`
  - `f_LastHudClickPos` $\to$ `_lastHudClickPos`
  - `f_CustomHudX` / `f_CustomHudY` $\to$ `_customHudX` / `_customHudY`
  - `f_FloatingHud` $\to$ `_floatingHud`
  - `f_FloatingHudTopMost` $\to$ `_floatingHudTopMost`
  - `f_FloatingHudThread` $\to$ `_floatingHudThread`
  - `f_FloatingForm` $\to$ `_floatingForm`
  - `f_IsStartingFloatingHud` $\to$ `_isStartingFloatingHud`
  - `f_a_110` $\to$ `_showHud`
  - `f_A_141` $\to$ `_tapeTicksQueue`
  - `f_A_142` $\to$ `_dataLock`
  - `f_A_143` $\to$ `_lastVel1AlertUtc`
  - `f_a_144` $\to$ `_lastVel2AlertUtc`
  - `f_B_145` $\to$ `_lastConfluenceAlertUtc`
  - `f_A_146` $\to$ `_rtdClient`
  - `f_A_147` $\to$ `_instrumentPreset`
  - `f_D_148` $\to$ `_rtdUnderlyingSymbol`
  - `f_a_149` $\to$ `_currentAtmStrike`
  - `f_E_150` $\to$ `_isChainSubscribed`
  - `f_A_151` $\to$ `_subscribedStrikePairs`
  - `f_a_152` $\to$ `_optionsPollTimer`
  - `f_A_153` $\to$ `_optionsSnapshotsQueue`
  - `f_A_154` $\to$ `_latestOptionsSnapshot`
- **Renombramiento de Métodos**:
  - `m_A_155` $\to$ `OnOptionsPollTimerElapsed`
  - `m_A_156` $\to$ `OnSymbolNewLast`
  - `m_A_157` $\to$ `FormatVolumeNumber`
  - `m_A_158` $\to$ `DrawAutoFitText`
  - `m_A_159` $\to$ `RenderHud`
  - `m_A_160` $\to$ `PlayAlertSoundAsync`
  - `m_A_161` $\to$ `CreateRoundedRectPath` (actualizado también en [`FloatingHudForm.cs`](../FloatingHudForm.cs))
  - `m_a_164` $\to$ `FormatDollarFlow`

### 3.2 Límites Arquitectónicos e Invariantes
- [x] **Cero dependencias externas**: No se añaden paquetes NuGet (`<PackageReference>`) en `VelocityHubIndicator.csproj`.
- [x] **Sincronización de colas en tiempo real**: Toda lectura/escritura en `_tapeTicksQueue` (ticks) y `_optionsSnapshotsQueue` (muestras de opciones) se realiza dentro de `lock (_dataLock)`.
- [x] **Seguridad STA y Cross-Thread en HUD Flotante**: `FloatingHudForm` mantiene hilo `ApartmentState.STA`, `BackColor` con `Alpha == 255` e invocaciones seguras vía `InvokeRequired` / `BeginInvoke`.
- [x] **Seguridad GDI+ y limpieza en `OnClear`**: Todos los recursos `Pen`, `Brush`, `Font`, `GraphicsPath` se liberan con `using` / `Dispose()`, y `OnClear()` libera timers, eventos, formularios flotantes y cliente RTD.
- [x] **Invariantes cuantitativas y COM RTD**: Se preservan la histéresis ATM (`0.75` / `0.65`), las fórmulas de `KINETIC`/`GEX`/`DEX`/`VANNA` con EMA (`0.1`/`0.9`) y el motor compartido `TOS_RTD_ENGINE_DICT` en `TosRtdClient`.

---

## 4. Criterios de Aceptación y Validación (TDD / Verificación)

- [x] CA-01: el validador termina con código 0 (0 errores de compilación, 0 violaciones de guardrails, 0 warnings CS0649 en el proyecto)
- [x] CA-02: el artefacto se genera/despliega en la ruta esperada (`C:\AMP Quantower\Settings\Scripts\Indicators\VelocityHub-vX.dll`)
- [x] CA-03: el 100% de los archivos `.cs` del proyecto está libre de patrones ofuscados (`NestedType_`, `f_A_`, `f_a_`, `m_A_`, `m_a_`), verificado por el Guardrail 8 en `validate-spec.ps1`
- [x] CA-04: `AGENTS.md`, `SKILL.md`, `SYSTEM_SPEC.md`, `TEMPLATE_SPEC.md` y `validate-spec.ps1` actualizados con los identificadores semánticos definitivos

