# SPEC-006: Organización de la Ventana de Configuración por Bloques y Eliminación de Duplicados de Sonido

- **Estado**: `VERIFICADA`
- **Fecha**: 2026-11-01
- **Autor / Arquitecto**: Equipo de Arquitectura Cuantitativa
- **Archivos Afectados**:
  - [`VelocityHubIndicator.cs`](../VelocityHubIndicator.cs)
  - [`specs/SYSTEM_SPEC.md`](SYSTEM_SPEC.md)

---

## 1. Intención de Negocio (Agile / Propósito)

### Problema o Necesidad
La ventana de configuración de `VelocityHub-vX` en Quantower presenta tres problemas de usabilidad:
1. **Campos de sonido duplicados (6 entradas para 3 alertas)**: Las propiedades `HudVelocityAlertCustomSound1`, `HudVelocityAlertCustomSound2` y `ConfluenceAlertCustomSound` están decoradas con `[InputParameter]` (generando cajas de texto planas) y, simultáneamente, se agregan como `SettingItemFile` en `Settings`.
2. **Coordenadas manuales expuestas innecesariamente**: `CustomHudX`, `CustomHudY`, `FloatingHudX` y `FloatingHudY` ocupan 4 filas en la configuración pese a que el posicionamiento se realiza arrastrando el HUD con el ratón.
3. **Colisión de `SortIndex` y falta de bloques visuales (`SettingItemSeparatorGroup`)**: Los índices `115..119` están duplicados entre coordenadas y colores, mezclando controles sin bloques colapsables nativos de Quantower.

### Historia de Usuario
> **Como** trader cuantitativo usuario de `VelocityHub-vX` en Quantower,  
> **quiero** que la ventana de configuración esté estructurada en 6 bloques lógicos (`SettingItemSeparatorGroup`), con un único selector de archivo `.wav` (`SettingItemFile`) por cada alerta y con las coordenadas de arrastre ocultas de la vista pero persistidas automáticamente,  
> **para** configurar el indicador de forma limpia, rápida y sin parámetros duplicados ni desordenados.

---

## 2. Comportamiento Esperado (BDD - Escenarios de Negocio)

### Escenario 1: Visualización agrupada en 6 bloques y un solo selector `.wav` por alerta
- **Dado (Given)** que el usuario abre la ventana de configuración de `Velocity HUB` en Quantower,
- **Cuando (When)** Quantower consulta la propiedad `Settings` del indicador,
- **Entonces (Then)** los parámetros se presentan agrupados en 6 bloques (`1. General y Modo del HUD`, `2. Flujo de Cinta (Fila 1)`, `3. Opciones 0DTE (Fila 2)`, `4. Alertas y Sonido`, `5. Tamaño y Posición del HUD`, `6. Colores y Tema Visual`), mostrando únicamente 3 selectores `SettingItemFile` para los archivos `.wav` (uno para V1, uno para V2 y uno para Confluencia) y sin colisiones de `SortIndex`.

### Escenario 2: Persistencia invisible de coordenadas arrastradas con el ratón
- **Dado (Given)** que el usuario arrastra el HUD en el gráfico o en modo flotante y guarda la plantilla del gráfico,
- **Cuando (When)** Quantower serializa y deserializa `Settings`,
- **Entonces (Then)** `CustomHudX`, `CustomHudY`, `FloatingHudX` y `FloatingHudY` se guardan y restauran mediante `SettingItemInteger` con `VisibilityMode = VisibilityMode.Hidden` sin mostrarse en la ventana de configuración.

---

## 3. Plano Técnico (SDD - Contrato para la IA)

### 3.1 Componentes y Estructuras de Datos
- **Parámetros de Entrada (`[InputParameter]`) y `SortIndex` sin colisiones**:
  - **Sección Superior Directa (Sin desplegable, `SeparatorGroup = null`, `SortIndex` `11..13`)**:
    - `ShowOptionsRow` (`11`), `FloatingHud` (`12`), `FloatingHudTopMost` (`13`). Se muestran directamente desplegados en la parte superior de la ventana sin cabecera colapsable. Se elimina la opción redundante `ShowHud` (`Mostrar HUD`).
  - **Bloque 1 — `1. Flujo de Cinta (Fila 1)` (`SortIndex` `20..23`)**:
    - `HudDeltaInterval` (`20`), `HudVelocityInterval` (`21`), `HudVelocityInterval2` (`22`), `HudAvgVolMinutes` (`23`).
  - **Bloque 2 — `2. Opciones 0DTE (Fila 2)` (`SortIndex` `50..54`)**:
    - `GexUnderlying` (`50`), `KineticIntervalSeconds` (`51`), `GexIntervalSeconds` (`52`), `DexIntervalSeconds` (`53`), `VannaIntervalSeconds` (`54`).
  - **Bloque 3 — `3. Alertas y Sonido` (`SortIndex` `70..94`)**:
    - `EnableHudVelocityAlert1` (`70`), `HudVelocityAlertThreshold1` (`71`), `HudVelocityAlertCustomSound1` (`SettingItemFile`, `72`, sin `[InputParameter]`).
    - `EnableHudVelocityAlert2` (`80`), `HudVelocityAlertThreshold2` (`81`), `HudVelocityAlertCustomSound2` (`SettingItemFile`, `82`, sin `[InputParameter]`).
    - `EnableConfluenceAlert` (`90`), `ConfluenceThreshold` (`91`), `ConfluenceMinDelta` (`92`), `ConfluenceRequiresVolume` (`93`), `ConfluenceAlertCustomSound` (`SettingItemFile`, `94`, sin `[InputParameter]`).
  - **Bloque 4 — `4. Tamaño y Posición del HUD` (`SortIndex` `110..115`)**:
    - `HudScale` (`110`), `HudWidth` (`111`), `HudHeight` (`112`), `HudOpacity` (`113`), `HudMarginX` (`114`), `HudMarginY` (`115`).
    - `CustomHudX`, `CustomHudY`, `FloatingHudX`, `FloatingHudY` sin `[InputParameter]` y persistidos en `Settings` con `VisibilityMode = VisibilityMode.Hidden`.
  - **Bloque 5 — `5. Colores y Tema Visual` (`SortIndex` `130..140`)**:
    - `EnableDynamicBackground` (`130`), `HudBgColor` (`131`), `BorderColor` (`132`), `SeparatorColor` (`133`), `AskColor` (`134`), `BidColor` (`135`), `Vol1Color` (`136`), `Vol2Color` (`137`), `AvgVolColor` (`138`), `LabelColor` (`139`), `TimeColor` (`140`).
- **Asignación de `SettingItemSeparatorGroup` en `Settings` y Orden del Código**:
  - En el `getter` de `Settings`, se crean los 6 objetos `SettingItemSeparatorGroup` con `SortIndex` de `-1060` a `-1010` (`-1060`, `-1050`, `-1040`, `-1030`, `-1020`, `-1010`), ubicándose todos por encima del grupo nativo `VER` de Quantower (`SortIndex = -999`) y de `Timeframe visibility` (`SortIndex = 1000`).
  - Solo los parámetros propios del indicador (aquellos que provienen del grupo de entrada por defecto de `[InputParameter]` con `SortIndex >= 10` y los 3 `SettingItemFile` de audio) se asignan a los 6 bloques, preservando intacto el `SeparatorGroup` de los elementos nativos de Quantower (`VER` y `Timeframe visibility`).
  - Las variables privadas (campos), propiedades de configuración (`[InputParameter]`) y métodos internos en [`VelocityHubIndicator.cs`](../VelocityHubIndicator.cs) siguen exactamente el mismo orden estructural de los 6 bloques (`1. General y Modo del HUD`, `2. Flujo de Cinta`, `3. Opciones 0DTE`, `4. Alertas y Sonido`, `5. Tamaño y Posición del HUD`, `6. Colores y Renderizado`).

### 3.2 Límites Arquitectónicos e Invariantes
- [x] **Cero dependencias externas**: No se añaden paquetes NuGet (`<PackageReference>`) en `VelocityHubIndicator.csproj`.
- [x] **Sincronización de colas en tiempo real**: Toda lectura/escritura en `_tapeTicksQueue` (ticks) y `_optionsSnapshotsQueue` (muestras de opciones) se realiza dentro de `lock (_dataLock)`.
- [x] **Seguridad STA y Cross-Thread en HUD Flotante**: `FloatingHudForm` mantiene hilo `ApartmentState.STA`, `BackColor` con `Alpha == 255` e invocaciones seguras vía `InvokeRequired` / `BeginInvoke`.
- [x] **Seguridad GDI+ y limpieza en `OnClear`**: Todos los recursos `Pen`, `Brush`, `Font`, `GraphicsPath` se liberan con `using` / `Dispose()`, y `OnClear()` libera timers, eventos, formularios flotantes y cliente RTD.
- [x] **Invariantes cuantitativas y COM RTD**: Se preservan la histéresis ATM (`0.75` / `0.65`), las fórmulas de `KINETIC`/`GEX`/`DEX`/`VANNA` con EMA (`0.1`/`0.9`) y el motor compartido `TOS_RTD_ENGINE_DICT` en `TosRtdClient`.

---

## 4. Criterios de Aceptación y Validación (TDD / Verificación)

- [x] CA-01: el validador termina con código 0 (0 errores de compilación, 0 violaciones de guardrails)
- [x] CA-02: el artefacto se genera/despliega en la ruta esperada (`C:\AMP Quantower\Settings\Scripts\Indicators\VelocityHub-vX.dll`)
- [x] CA-03: las propiedades de sonido (`HudVelocityAlertCustomSound1`, `HudVelocityAlertCustomSound2`, `ConfluenceAlertCustomSound`) ya no tienen `[InputParameter]` duplicado y se exponen únicamente mediante `SettingItemFile` en el bloque `4. Alertas y Sonido`
- [x] CA-04: las coordenadas manuales (`CustomHudX`, `CustomHudY`, `FloatingHudX`, `FloatingHudY`) están ocultas de la UI (`VisibilityMode.Hidden`) pero se serializan/restauran en `Settings`

