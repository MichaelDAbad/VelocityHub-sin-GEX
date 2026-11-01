# AGENTS.md — Contrato Digital y Gobernanza SDD (Spec-Driven Development)

> **PROHIBIDO EL VIBE CODING**: Ningún agente de IA ni desarrollador puede modificar el código fuente de `VelocityHub-vX` por impulso o encadenando parches improvisados. Todo cambio debe gobernarse por una **Especificación Técnica (`Spec`)** y superar la validación automatizada.

---

## 1. Contexto de Negocio y Propósito del Sistema

**`VelocityHub-vX`** (`Velocity HUB`) es un indicador cuantitativo institucional de velocidad de cinta (*Tape Velocity*) y flujo de opciones 0DTE en tiempo real para **Quantower** (`.NET 8.0-windows7.0` con referencias compartidas `.NET 10.0.13` y `WindowsForms`). Monitorea y renderiza un panel HUD (en lienzo o en ventana flotante independiente) con dos filas de telemetría de alta frecuencia y un motor de alertas sonoras:
1. **Fila 1 — Flujo de Cinta del Subyacente (`Symbol.NewLast`)**: Delta agresor (`DELTA`), velocidad de volumen en dos ventanas configurables (`VOL` V1 y V2) y volumen acumulado en ventana de minutos (`VOL` en `m`).
2. **Fila 2 — Velocidad de Flujo de Opciones 0DTE (`Tos.RTD`)**: Tasa de cambio en ventanas deslizantes para **KINETIC**, **GEX** (Gamma Exposure), **DEX** (Delta Exposure) y **VANNA** sobre una cadena de 31 strikes (`ATM ± 15`) suscrita mediante el servidor COM de **ThinkOrSwim (`Tos.RTD`)**, con detección de picos (`⚡` cuando supera `1.15×` su EMA) y alertas de **Confluencia** direccional.

---

## 2. El Ciclo de Trabajo SDD en 4 Pasos (Obligatorio para la IA)

Para que el SDD sea ágil y no burocrático, todo cambio se clasifica primero según su impacto:

### 2.0 Clasificación de Cambios: ¿Vía Rápida o Spec Completa?

| Nivel | Tipo de Cambio | Ejemplos en `VelocityHub-vX` | Requisito SDD |
| :--- | :--- | :--- | :--- |
| **Nivel 1: Micro-Cambio (Vía Rápida)** | Ajustes cosméticos, constantes visuales, valores por defecto o textos que **no** alteran lógica, fórmulas, hilos ni arquitectura. | Cambiar color por defecto (`AskColor`, `BidColor`, `HudBgColor`), dimensiones base (`HudWidth`, `HudHeight`, `HudScale`), opacidad (`HudOpacity`), umbrales por defecto (`HudVelocityAlertThreshold1`) o textos de etiquetas del HUD. | **Sin archivo Spec nuevo**. Basta con confirmar el valor exacto, aplicar el cambio directo en código, actualizar [`specs/SYSTEM_SPEC.md`](specs/SYSTEM_SPEC.md) (solo si ese valor figuraba allí) y ejecutar `.\scripts\validate-spec.ps1`. |
| **Nivel 2: Feature / Arquitectura (Spec Completa)** | Nuevas métricas/funciones, cambios de fórmulas, nuevas fuentes/instrumentos, cambios de layout del HUD, motor de I/O COM RTD o concurrencia/hilos. | Cambiar fórmulas de `KINETIC`/`GEX`/`DEX`/`VANNA` en `OnOptionsPollTimerElapsed`, modificar el layout en `RenderHud`, alterar la ventana flotante [`FloatingHudForm.cs`](FloatingHudForm.cs), tocar el motor COM en [`TosRtdClient.cs`](TosRtdClient.cs) o agregar presets en [`InstrumentPreset.cs`](InstrumentPreset.cs). | **Ciclo SDD Completo** con creación o actualización de `specs/NNN-nombre-feature.spec.md`. |

---

Cada solicitud de **Nivel 2** (y los pasos 1, 3 y 4 para **Nivel 1**) **DEBE** seguir estrictamente este flujo:

### Paso 1: Capturar la Intención (Agile / Negocio)
- Comprender el objetivo cuantitativo, visual o de estabilidad antes de tocar una sola línea de C#.
- Si la petición del usuario es ambigua, **preguntar y acotar** antes de asumir o modificar código.

### Paso 2: Diseñar el Plano (`The Spec`)
- **Si es Nivel 1 (Micro-Cambio Cosmético)**: Omitir la creación de un nuevo archivo `.spec.md` para evitar burocracia; verificar únicamente que no colisione con [`specs/SYSTEM_SPEC.md`](specs/SYSTEM_SPEC.md).
- **Si es Nivel 2 (Feature / Lógica / Estructura)**: Crear o actualizar una especificación en `specs/NNN-nombre-feature.spec.md` basada en [`specs/TEMPLATE_SPEC.md`](specs/TEMPLATE_SPEC.md), definiendo **Escenarios BDD (`Given/When/Then`)**, **Componentes afectados**, **Invariantes** y **Criterios de Aceptación**.

### Paso 3: Ejecución Asistida (Fabricación Acotada)
- Escribir el código ciñéndose **únicamente** a los archivos, firmas y límites arquitectónicos aprobados en la Spec.
- Preservar intactos los comentarios, contratos e invariantes existentes que sean ajenos al cambio.

### Paso 4: Validación Automatizada (TDD / Verificación — Obligatorio en Nivel 1 y Nivel 2)
- Ejecutar siempre el validador de cumplimiento SDD y compilación:
  ```powershell
  powershell -ExecutionPolicy Bypass -File .\scripts\validate-spec.ps1
  ```
- Si la compilación o cualquier regla arquitectónica falla, la IA debe corregir antes de dar la tarea por terminada.

---

## 3. Mapa de Arquitectura y Componentes del Proyecto

| Archivo | Rol Arquitectónico | Responsabilidad Principal |
| :--- | :--- | :--- |
| [`VelocityHubIndicator.cs`](VelocityHubIndicator.cs) | Core Indicator, Tape/Options Engine & HUD Renderer | Ciclo de vida Quantower (`OnInit`, `OnPaintChart`, `OnClear`), ingesta de cinta (`OnSymbolNewLast` en `Symbol.NewLast`), muestreo de opciones cada `500ms` (`OnOptionsPollTimerElapsed`), cálculo de `KINETIC`/`GEX`/`DEX`/`VANNA` con EMA (`0.1`/`0.9`), renderizado GDI+ del HUD (`RenderHud`), drag & drop en gráfico y disparo de alertas WAV (`PlayAlertSoundAsync`). |
| [`FloatingHudForm.cs`](FloatingHudForm.cs) | Floating STA WinForms HUD | Ventana flotante sin bordes (`FormBorderStyle.None`) ejecutada en hilo STA dedicado (`20 FPS` vía `_updateTimer` de `50ms`), arrastre nativo Win32 (`WM_NCLBUTTONDOWN`), menú contextual (`TopMost`, centrar, cerrar) y sincronización segura entre hilos (`InvokeRequired` / `BeginInvoke`). |
| [`TosRtdClient.cs`](TosRtdClient.cs) | Shared COM STA Engine | Cliente COM hacia `Tos.RTD` con motor compartido en `AppDomain` (`TOS_RTD_ENGINE_DICT`), hilo STA en segundo plano (`TOS_RTD_SHARED_COM`), conteo de referencias por tópico (`_topicRefCounts`) y liberación segura de recursos COM (`ServerTerminate` + `Marshal.ReleaseComObject`). |
| [`RtdUpdateSink.cs`](RtdUpdateSink.cs) | COM Event Sink | Implementación `[ComVisible(true)]` de [`IRTDUpdateEvent`](IRTDUpdateEvent.cs) para recibir notificaciones `UpdateNotify()` y `HeartbeatInterval` (`_heartbeatInterval = 200ms`) desde el servidor RTD de ThinkOrSwim. |
| [`IRTDUpdateEvent.cs`](IRTDUpdateEvent.cs) | COM Interface Contract | Contrato COM `IDispatch` con GUID `A43788C1-D91B-11D3-8F39-00C04F3651B8` y `DispId(10, 11, 12)` estándar de Excel RTD Server. |
| [`OptionSymbolBuilder.cs`](OptionSymbolBuilder.cs) | Domain Symbol Engine | Construcción determinista de símbolos de opciones OPRA/TOS para equities, índices (`SPXW`/`SPX`, `NDXP`/`NDX`, `VIXW`/`VIX`) y futuros CME (`/NQ`, `/ES`, `/YM`), cálculo de strike ATM (`CalcATM`) y calendarios de expiración 0DTE/Weekly/Wednesday/MWF/Monthly (zona horaria `Eastern Standard Time`). |
| [`InstrumentPreset.cs`](InstrumentPreset.cs) | Static Instrument Catalog | Catálogo de 19 instrumentos preconfigurados (`QQQ`, `SPY`, `SPX`, `NDX`, `/NQ`, `/ES`, `/YM`, `DIA`, `XLK`, `NVDA`, `MSFT`, `AAPL`, `UVXY`, `VIX`, `USO`, `XLE`, `XOP`, `OIH`, `$TICK/Q`) con `StrikeInterval`, `ContractMultiplier`, `Exchange` y alias de resolución (`GetByName`). |
| [`OptionContract.cs`](OptionContract.cs) / [`OptionType.cs`](OptionType.cs) | Domain Value Objects | Modelos de contratos de opciones (`Symbol`, `Strike`, `OptionType.Call` / `OptionType.Put`, `IsATM`, `IsITM`). |
| [`TopicInfo.cs`](TopicInfo.cs) | RTD State Model | Modelo de estado interno de cada tópico RTD suscrito (`TopicId`, `Symbol`, `QuoteType`, `Value`, `LastUpdate`). |
| [`VelocityHubIndicator.csproj`](VelocityHubIndicator.csproj) | Build & Speed Kit Deploy | Configuración de compilación `.NET 8.0-windows7.0` con referencias compartidas `.NET 10.0.13`, `TradingPlatform.BusinessLayer.dll` y despliegue automático post-build (`CopyToQuantower`) hacia `C:\AMP Quantower\Settings\Scripts\Indicators`. |

---

## 4. Límites Arquitectónicos Estrictos (Guardrails)

### 4.1 Librerías Permitidas y Prohibidas
- **PERMITIDAS**:
  - BCL estándar de `.NET` (`System.*`, `System.Collections.Concurrent`, `System.Runtime.InteropServices`, `System.Threading`, `System.Timers`, `System.Media`).
  - `System.Drawing` / `System.Drawing.Drawing2D` (requerido para el renderizado GDI+ del HUD en el gráfico y en la ventana flotante).
  - `System.Windows.Forms` (requerido para `FloatingHudForm` y el bombeo de mensajes COM `Application.DoEvents()` en `TosRtdClient`).
  - `user32.dll` vía P/Invoke en `FloatingHudForm` (`SendMessage`, `ReleaseCapture`) exclusivamente para el arrastre nativo de la ventana sin bordes.
  - `TradingPlatform.BusinessLayer` (API oficial de Quantower con `<Private>false</Private>`).
- **PROHIBIDAS**:
  - **Cero paquetes NuGet externos** (`<PackageReference>`): El indicador se despliega copiando exclusivamente una única DLL (`VelocityHub-vX.dll` vía `$(TargetPath)`) a `C:\AMP Quantower\Settings\Scripts\Indicators` mediante el target `CopyToQuantower` (sin `.pdb`, `.deps.json` ni DLLs de terceros); cualquier dependencia externa rompe la carga dinámica en Quantower.
  - Prohibido bloquear el hilo de renderizado (`OnPaintChart` / `RenderHud`) con llamadas de red, `Thread.Sleep` o reproducción síncrona de audio (el audio debe ejecutarse siempre en `ThreadPool.QueueUserWorkItem`).

### 4.2 Invariantes Críticas que NUNCA deben romperse
1. **Sincronización Multihilo de Colas de Tiempo Real (`lock (_dataLock)`)**:
   - Todo acceso (lectura, encolado, desencolado o limpieza) a la cola de ticks de cinta (`_tapeTicksQueue`) y a la cola de instantáneas de opciones (`_optionsSnapshotsQueue`) entre el evento `Symbol.NewLast` (`OnSymbolNewLast`), el timer de `500ms` (`OnOptionsPollTimerElapsed`), el hilo de renderizado (`RenderHud`) y `OnClear()` **DEBE** estar protegido por `lock (_dataLock)`.
2. **Aislamiento STA y Seguridad Cross-Thread del HUD Flotante (`FloatingHudForm`)**:
   - El hilo de `FloatingHudForm` (`_floatingHudThread`) debe crearse siempre con `SetApartmentState(ApartmentState.STA)` e `IsBackground = true`, protegido por `lock (s_FloatingHudGlobalLock)` y `lock (s_FormsLock)`.
   - Toda mutación de controles WinForms desde hilos externos (`ForceClose`, `UpdateTopMost`, `SetIndicator`) debe verificar `InvokeRequired` / `IsHandleCreated` y despachar con `BeginInvoke`.
   - El `BackColor` del formulario WinForms debe tener siempre `Alpha == 255` (`Color.FromArgb(255, bg.R, bg.G, bg.B)`).
3. **Cero Fugas de Recursos GDI+ y Ciclo de Vida Limpio (`OnClear`)**:
   - Todo objeto `Pen`, `SolidBrush`, `LinearGradientBrush`, `Font` y `GraphicsPath` instanciado en `RenderHud` y `DrawCloseButton` debe estar envuelto en `using` (y en `DrawAutoFitText` liberarse explícitamente con `font.Dispose()` en cada iteración de ajuste de tamaño).
   - `OnClear()` debe detener el HUD flotante (`StopFloatingHud()`, `FloatingHudForm.CloseAllFormsForIndicator(this)`), desuscribir eventos de mouse y `Symbol.NewLast`, detener/liberar el timer `_optionsPollTimer` y ejecutar `_rtdClient?.Dispose()`.
4. **Histéresis de ATM (Anti-Flicker) y Ventana de 31 Strikes (`ATM ± 15`)**:
   - En `OnOptionsPollTimerElapsed`, el strike ATM debe respetar la banda de histéresis (`0.75 × StrikeInterval` para retención y `0.65 × StrikeInterval` para re-suscripción) sobre la ventana de `i = -15` a `15` (31 strikes Call/Put) para evitar tormentas de suscripciones COM.
5. **Invariante de Fórmulas Cuantitativas (`KINETIC`, `GEX`, `DEX`, `VANNA`) y EMA**:
   - El cálculo instantáneo en `OnOptionsPollTimerElapsed` debe preservar el filtro anti-outliers de `KINETIC` (`< 20000000.0`), el fallback de Gamma (`0.001` cuando `GAMMA == 0`), el suavizado exponencial de línea base (`0.1 * actual + 0.9 * previo`) y el umbral de pico relámpago (`⚡` cuando supera `1.15×` la EMA en `FormatOptionMetricCell`).
6. **Motor COM STA Compartido en `AppDomain` (`TosRtdClient`)**:
   - `TosRtdClient` debe conservar el motor compartido registrado en `AppDomain.CurrentDomain` bajo la clave `"TOS_RTD_ENGINE_DICT"`, ejecutando toda llamada COM (`ServerStart`, `ConnectData`, `RefreshData`, `DisconnectData`, `ServerTerminate`, `Marshal.ReleaseComObject`) en un único hilo `ApartmentState.STA` (`TOS_RTD_SHARED_COM`) y respetando el contrato `IRTDUpdateEvent` (`A43788C1-D91B-11D3-8F39-00C04F3651B8`).
