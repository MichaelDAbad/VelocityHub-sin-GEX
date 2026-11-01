# SPEC-XXX: [Título corto y preciso]

- **Estado**: `BORRADOR` | `APROBADA` | `IMPLEMENTADA` | `VERIFICADA`
- **Fecha**: YYYY-MM-DD
- **Autor / Arquitecto**: [Nombre]
- **Archivos Afectados**: [lista explícita de archivos permitidos para modificar]

---

## 1. Intención de Negocio (Agile / Propósito)

### Problema o Necesidad
[Describir con precisión qué problema cuantitativo, visual, de alertas o de infraestructura se resuelve en `VelocityHub-vX` y por qué.]

### Historia de Usuario
> **Como** trader cuantitativo / usuario de `VelocityHub-vX` en Quantower,  
> **quiero** [acción o capacidad específica],  
> **para** [beneficio medible en la lectura de velocidad de cinta/opciones o en la estabilidad del sistema].

---

## 2. Comportamiento Esperado (BDD - Escenarios de Negocio)

### Escenario 1: [flujo principal]
- **Dado (Given)** que [estado inicial del indicador / flujo de cinta `Symbol.NewLast` / conexión RTD / parámetros del HUD],
- **Cuando (When)** [ocurre el evento de mercado, tick de timer o interacción del usuario],
- **Entonces (Then)** [resultado exacto y observable en las métricas, alertas o renderizado del HUD].

### Escenario 2: [caso borde / fallo / datos inválidos]
- **Dado (Given)** que [condición límite, ej. servidor `Tos.RTD` desconectado, `GAMMA == 0`, cambio rápido de `FloatingHud` o coordenadas fuera de pantalla],
- **Cuando (When)** [se ejecuta el muestreo de `500ms`, el renderizado del HUD o el cierre del indicador],
- **Entonces (Then)** [comportamiento seguro garantizado sin excepciones no controladas, fugas GDI+ ni bloqueos de UI].

---

## 3. Plano Técnico (SDD - Contrato para la IA)

### 3.1 Componentes y Estructuras de Datos
- **Parámetros de Entrada (`[InputParameter]`)**:
  - [Especificar nombre, `SortIndex`, rango, valor por defecto o indicar "Sin cambios"].
- **Modelos y Campos Internos**:
  - [Especificar clases/campos nuevos o modificados y su sincronización multihilo].
- **Fórmulas / Algoritmos Exactos**:
  - [Definir la ecuación matemática o lógica paso a paso sin ambigüedad].

### 3.2 Límites Arquitectónicos e Invariantes
- [ ] **Cero dependencias externas**: No se añaden paquetes NuGet (`<PackageReference>`) en `VelocityHubIndicator.csproj`.
- [ ] **Sincronización de colas en tiempo real**: Toda lectura/escritura en `_tapeTicksQueue` (ticks) y `_optionsSnapshotsQueue` (muestras de opciones) se realiza dentro de `lock (_dataLock)`.
- [ ] **Seguridad STA y Cross-Thread en HUD Flotante**: `FloatingHudForm` mantiene hilo `ApartmentState.STA`, `BackColor` con `Alpha == 255` e invocaciones seguras vía `InvokeRequired` / `BeginInvoke`.
- [ ] **Seguridad GDI+ y limpieza en `OnClear`**: Todos los recursos `Pen`, `Brush`, `Font`, `GraphicsPath` se liberan con `using` / `Dispose()`, y `OnClear()` libera timers, eventos, formularios flotantes y cliente RTD.
- [ ] **Invariantes cuantitativas y COM RTD**: Se preservan la histéresis ATM (`0.75` / `0.65`), las fórmulas de `KINETIC`/`GEX`/`DEX`/`VANNA` con EMA (`0.1`/`0.9`) y el motor compartido `TOS_RTD_ENGINE_DICT` en `TosRtdClient`.

---

## 4. Criterios de Aceptación y Validación (TDD / Verificación)

- [ ] CA-01: el validador termina con código 0 (0 errores de compilación, 0 violaciones de guardrails)
- [ ] CA-02: el artefacto se genera/despliega en la ruta esperada (`C:\AMP Quantower\Settings\Scripts\Indicators\VelocityHub-vX.dll`)
- [ ] CA-03: criterio funcional verificable del Escenario 1
- [ ] CA-04: criterio de resiliencia verificable del Escenario 2

