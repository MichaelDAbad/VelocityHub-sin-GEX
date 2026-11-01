# SPEC-002: Desofuscación Semántica de `RtdUpdateSink.cs` y `OptionSymbolBuilder.cs`

- **Estado**: `VERIFICADA`
- **Fecha**: 2026-11-01
- **Autor / Arquitecto**: Equipo de Arquitectura Cuantitativa
- **Archivos Afectados**:
  - [`RtdUpdateSink.cs`](../RtdUpdateSink.cs)
  - [`OptionSymbolBuilder.cs`](../OptionSymbolBuilder.cs)
  - [`specs/SYSTEM_SPEC.md`](SYSTEM_SPEC.md)
  - [`scripts/validate-spec.ps1`](../scripts/validate-spec.ps1)

---

## 1. Intención de Negocio (Agile / Propósito)

### Problema o Necesidad
Los módulos [`RtdUpdateSink.cs`](../RtdUpdateSink.cs) y [`OptionSymbolBuilder.cs`](../OptionSymbolBuilder.cs) conservan identificadores residuales producto de decompilación (`A`, `m_A_1`, `P_0`, `text`, `num`, `dateTime`, etc.) que dificultan el mantenimiento y la auditoría estática del motor de construcción de símbolos OPRA/CME y del sink de eventos COM RTD.

### Historia de Usuario
> **Como** arquitecto / desarrollador de `VelocityHub-vX`,  
> **quiero** reemplazar todos los nombres ofuscados de campos, métodos, parámetros y variables locales en `RtdUpdateSink.cs` y `OptionSymbolBuilder.cs` por identificadores semánticos del dominio financiero,  
> **para** asegurar legibilidad total sin alterar el comportamiento de cálculo de expiraciones ni el contrato COM `IRTDUpdateEvent`.

---

## 2. Comportamiento Esperado (BDD - Escenarios de Negocio)

### Escenario 1: Construcción idéntica de símbolos de opciones y expiraciones 0DTE/CME
- **Dado (Given)** un `InstrumentPreset` (equity, índice o futuro `/NQ`, `/ES`, `/YM`), una fecha de expiración y un strike,
- **Cuando (When)** se invocan `OptionSymbolBuilder.CalcATM`, `Get0DteExpiration`, `GetExpiration`, `BuildSymbol` o `GenerateChain`,
- **Entonces (Then)** el método privado `IsLastBusinessDayOfMonth` (antes `m_A_1`) y el diccionario `MonthCodes` (antes `A`) producen exactamente el mismo símbolo OPRA/CME que la línea base.

### Escenario 2: Preservación del intervalo de Heartbeat en `RtdUpdateSink`
- **Dado (Given)** una instancia de `RtdUpdateSink` conectada al servidor COM `Tos.RTD`,
- **Cuando (When)** se consulta o asigna `HeartbeatInterval` con un valor positivo o menor/igual a cero,
- **Entonces (Then)** el campo `_heartbeatInterval` (antes `A`, inicializado en `200`) retiene `200` por defecto e ignora valores `<= 0`, manteniendo intacto el contrato `[ComVisible(true)]` de `IRTDUpdateEvent`.

---

## 3. Plano Técnico (SDD - Contrato para la IA)

### 3.1 Componentes y Estructuras de Datos
- **Parámetros de Entrada (`[InputParameter]`)**: Sin cambios.
- **Renombramientos en [`RtdUpdateSink.cs`](../RtdUpdateSink.cs)**:
  - Campo `private int A = 200;` $\to$ `private int _heartbeatInterval = 200;`
- **Renombramientos en [`OptionSymbolBuilder.cs`](../OptionSymbolBuilder.cs)**:
  - Campo `private static readonly Dictionary<int, string> A` $\to$ `private static readonly Dictionary<int, string> MonthCodes`
  - Método `private static bool m_A_1(DateTime P_0)` $\to$ `private static bool IsLastBusinessDayOfMonth(DateTime date)`
  - Variables locales decompiladas (`dateTime`, `dateTime2`, `num`, `num2`, `num3`, `text`, `text2`, `text3`, `text4`, `value`, `value2`, `array`, `list`, `hashSet`) renombradas a identificadores descriptivos (`nextDay`, `firstOfMonth`, `daysUntilFriday`, `thirdFriday`, `yearSuffix`, `monthCode`, `weekOfMonth`, `dayCode`, `optionRight`, `strikeStr`, `exchangeSuffix`, `expDateStr`, `symbolRoot`, `contracts`, `strikes`).
- **Fórmulas / Algoritmos Exactos**: Sin cambios matemáticos ni lógicos (100% equivalencia funcional).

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
- [x] CA-03: `RtdUpdateSink.cs` y `OptionSymbolBuilder.cs` no contienen identificadores ofuscados (`A`, `m_A_1`, `P_0`) verificados por el Guardrail 8 en `validate-spec.ps1`
- [x] CA-04: `specs/SYSTEM_SPEC.md` actualizado con los nombres limpios de `RtdUpdateSink` y `OptionSymbolBuilder`

