# SPEC-003: Desofuscación Semántica y Limpieza de Clases Decompiladas en `TosRtdClient.cs`

- **Estado**: `VERIFICADA`
- **Fecha**: 2026-11-01
- **Autor / Arquitecto**: Equipo de Arquitectura Cuantitativa
- **Archivos Afectados**:
  - [`TosRtdClient.cs`](../TosRtdClient.cs)
  - [`AGENTS.md`](../AGENTS.md)
  - [`specs/SYSTEM_SPEC.md`](SYSTEM_SPEC.md)
  - [`scripts/validate-spec.ps1`](../scripts/validate-spec.ps1)

---

## 1. Intención de Negocio (Agile / Propósito)

### Problema o Necesidad
El módulo [`TosRtdClient.cs`](../TosRtdClient.cs) contiene 7 clases anidadas sintéticas generadas por el compilador C# y expuestas por el decompilador (`NestedType_2`, `NestedType_4`, `NestedType_17`, `NestedType_24`, `NestedType_33`, `NestedType_36`, `NestedType_43`) que producen decenas de advertencias `CS0649`, además de nombres ofuscados en todos sus campos y métodos estáticos (`A`, `B`, `f_A_47..74`, `m_A_75..81`). Es necesario limpiarlo y dotarlo de nombres semánticos sin alterar el contrato compartido en `AppDomain` (`"TOS_RTD_ENGINE_DICT"`), de modo que `VelocityHub-vX` y cualquier otro indicador en Quantower (`GEXLevels-vX`) sigan compartiendo el mismo motor COM RTD sin colisiones.

### Historia de Usuario
> **Como** arquitecto / desarrollador de `VelocityHub-vX`,  
> **quiero** eliminar las clases `NestedType_*` de `TosRtdClient.cs` y renombrar sus campos, colas y métodos internos con identificadores claros del dominio COM RTD preservando las claves de `"TOS_RTD_ENGINE_DICT"`,  
> **para** tener un cliente RTD legible, libre de warnings `CS0649` en ese archivo y 100% compatible con el motor compartido en `AppDomain`.

---

## 2. Comportamiento Esperado (BDD - Escenarios de Negocio)

### Escenario 1: Conexión o reutilización transparente del motor compartido `TOS_RTD_ENGINE_DICT`
- **Dado (Given)** que `TosRtdClient.Start()` se invoca al iniciar `VelocityHubIndicator`,
- **Cuando (When)** `AppDomain.CurrentDomain.GetData("TOS_RTD_ENGINE_DICT")` ya existe (creado por otra instancia o indicador) o aún no existe,
- **Entonces (Then)** `TosRtdClient` lee o registra exactamente las mismas 10 claves (`"Values"`, `"RefCounts"`, `"LockObj"`, `"Subscribe"`, `"UnsubscribeKey"`, `"IsConnected"`, `"Status"`, `"LastError"`, `"LoopCount"`, `"SubscribeLog"`) y ejecuta el bucle COM en el hilo STA `"TOS_RTD_SHARED_COM"` (`ComThreadLoop`).

### Escenario 2: Suscripción, refresco y liberación segura con conteo de referencias
- **Dado (Given)** que múltiples instancias suscriben y desuscriben tópicos mediante `Subscribe`, `UnsubscribePrefix`, `ClearAll` y `Dispose`,
- **Cuando (When)** el conteo en `_topicRefCounts` llega a `<= 1` o el número de clientes activos (`_activeClientInstances`) llega a `<= 0`,
- **Entonces (Then)** se encola la baja en `_unsubscribeQueue` hacia `UnsubscribeTopicInternal`, y al cerrarse el último cliente se agenda `_idleGraceTimer` (`5000ms` -> `OnIdleGraceTimerElapsed`) sin bloquear Quantower.

---

## 3. Plano Técnico (SDD - Contrato para la IA)

### 3.1 Componentes y Estructuras de Datos
- **Parámetros de Entrada (`[InputParameter]`)**: Sin cambios.
- **Eliminación de Clases Sintéticas**:
  - Se eliminan `NestedType_2`, `NestedType_4`, `NestedType_17`, `NestedType_24`, `NestedType_33`, `NestedType_36` y `NestedType_43`.
- **Mapa de Renombramiento en [`TosRtdClient.cs`](../TosRtdClient.cs)**:
  - `A` (`dynamic`) $\to$ `_rtdServer`
  - `f_A_47` (`RtdUpdateSink`) $\to$ `_updateSink`
  - `f_A_48` (`Thread`) $\to$ `_comThread`
  - `f_A_49` (`volatile bool`) $\to$ `_isRunning`
  - `f_a_50` (`volatile bool`) $\to$ `_isConnected`
  - `f_A_51` (`int`) $\to$ `_nextTopicId`
  - `f_A_52` (`Dictionary<int, TopicInfo>`) $\to$ `_topicsById`
  - `f_A_53` (`Dictionary<string, TopicInfo>`) $\to$ `_topicsByKey`
  - `f_a_54` (`object`) $\to$ `_engineStateLock`
  - `f_A_55` (`ConcurrentDictionary<string, double>`) $\to$ `_sharedValues`
  - `f_A_56` (`Dictionary<string, int>`) $\to$ `_topicRefCounts`
  - `B` (`object`) $\to$ `_sharedSubscriptionLock`
  - `f_A_57` (`Action<string, string>`) $\to$ `_sharedSubscribeAction`
  - `f_A_58` (`Action<string>`) $\to$ `_sharedUnsubscribeAction`
  - `f_A_59` (`Func<bool>`) $\to$ `_sharedIsConnectedFunc`
  - `f_A_60` (`Func<string>`) $\to$ `_sharedStatusFunc`
  - `f_a_61` (`Func<string>`) $\to$ `_sharedLastErrorFunc`
  - `f_A_62` (`Func<int>`) $\to$ `_sharedLoopCountFunc`
  - `f_B_63` (`Func<string>`) $\to$ `_sharedSubscribeLogFunc`
  - `f_A_64` (`bool`) $\to$ `_isEngineOwner`
  - `f_A_65` (`string`) $\to$ `_statusMessage`
  - `f_a_66` (`string`) $\to$ `_lastErrorMessage`
  - `f_B_67` (`string`) $\to$ `_subscribeLog`
  - `f_a_68` (`int`) $\to$ `_loopCount`
  - `f_A_69` (`ConcurrentQueue<(string, string)>`) $\to$ `_subscribeQueue`
  - `f_A_70` (`ConcurrentQueue<string>`) $\to$ `_unsubscribeQueue`
  - `f_B_71` (`int`) $\to$ `_activeClientInstances`
  - `f_A_72` (`System.Threading.Timer`) $\to$ `_idleGraceTimer`
  - `f_A_73` (`HashSet<string>`) $\to$ `_clientSubscribedKeys`
  - `f_a_74` (`bool`) $\to$ `_isDisposed`
  - `m_A_75()` $\to$ `ComThreadLoop()`
  - `m_A_76(string quoteType, string symbol)` $\to$ `SubscribeTopicInternal(string quoteType, string symbol)`
  - `m_A_77(string topicKey)` $\to$ `UnsubscribeTopicInternal(string topicKey)`
  - `m_a_78()` $\to$ `RefreshRtdTopics()`
  - `m_A_79(int topicId, object rawValue)` $\to$ `UpdateTopicValue(int topicId, object rawValue)`
  - `m_B_80()` $\to$ `TerminateComServer()`
  - `m_A_81(object state)` $\to$ `OnIdleGraceTimerElapsed(object state)`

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
- [x] CA-03: `TosRtdClient.cs` está 100% libre de `NestedType_*`, `f_A_*` y `m_A_*`, verificado por el Guardrail 8 en `validate-spec.ps1`
- [x] CA-04: `AGENTS.md` y `specs/SYSTEM_SPEC.md` actualizados reflejando los nombres limpios de `TosRtdClient`

