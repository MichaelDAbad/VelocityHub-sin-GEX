---
name: sdd-workflow
description: >-
  Flujo de trabajo oficial de Spec-Driven Development (SDD) para VelocityHub-vX.
  Activar esta skill siempre que el usuario solicite diseñar, planificar,
  modificar, refactorizar o agregar una funcionalidad o corrección en el indicador.
---

# Flujo de Trabajo SDD (Spec-Driven Development)

Esta skill implementa la metodología **Spec-Driven Development** en 4 pasos para evitar el *Vibe Coding* y garantizar calidad institucional en `VelocityHub-vX`.

## Cuándo activar esta Skill
- Cuando el usuario pida una nueva característica, métrica, alerta, ajuste visual en el HUD (en gráfico o flotante), refactorización de nombres o cambio en `TosRtdClient`.
- Cuando el usuario pida crear o actualizar una `Spec`.
- Antes de realizar cualquier cambio en los archivos `.cs` o `.csproj`.

---

## Clasificación Previa: Nivel 1 (Vía Rápida) vs. Nivel 2 (Spec Completa)

Antes de empezar, clasifica la petición según [`AGENTS.md`](../../../AGENTS.md):

1. **Nivel 1 — Micro-Cambio Cosmético (Vía Rápida)**:
   - *Aplica a*: Colores por defecto, dimensiones base (`HudWidth`, `HudHeight`, `HudScale`), opacidades, márgenes (`HudMarginX`, `HudMarginY`), textos cortos o valores por defecto de `[InputParameter]` que no tocan lógica, fórmulas, hilos ni estructura.
   - *Flujo*: **No crees un archivo `.spec.md` nuevo**. Confirma el valor exacto, aplica el cambio puntual en C#, actualiza [`specs/SYSTEM_SPEC.md`](../../../specs/SYSTEM_SPEC.md) solo si ese valor estaba documentado allí, y ejecuta obligatoriamente `.\scripts\validate-spec.ps1` para compilar, auditar guardrails y desplegar a Quantower.
2. **Nivel 2 — Cambio Funcional, Cuantitativo o Arquitectónico (Ciclo Completo)**:
   - *Aplica a*: Nuevas métricas o alertas, cambios en fórmulas (`KINETIC`, `GEX`, `DEX`, `VANNA`, confluencia), renombrado de símbolos ofuscados, nuevas fuentes/instrumentos, cambios de layout del HUD, ventana flotante (`FloatingHudForm`) o concurrencia/RTD (`TosRtdClient`).
   - *Flujo*: Sigue los 4 pasos completos creando `specs/NNN-nombre-corto.spec.md`.

---

## Procedimiento Paso a Paso

### Paso 1: Capturar la Intención y Consultar el Plano Maestro
1. Lee [`AGENTS.md`](../../../AGENTS.md) y [`specs/SYSTEM_SPEC.md`](../../../specs/SYSTEM_SPEC.md) para verificar el estado actual de los componentes y las invariantes arquitectónicas.
2. Si la solicitud del usuario tiene ambigüedades (por ejemplo, cómo debe comportarse ante datos faltantes de RTD, qué umbral de alerta aplicar o qué impacto tendrá en el modo flotante vs. modo gráfico), **pregunta antes de codificar**.

### Paso 2: Diseñar o Actualizar el Plano (`The Spec`)
1. Crea un nuevo archivo en `specs/NNN-nombre-corto.spec.md` utilizando la plantilla [`specs/TEMPLATE_SPEC.md`](../../../specs/TEMPLATE_SPEC.md).
2. Define con precisión:
   - **Intención de Negocio (Agile)**: Qué problema resuelve y la Historia de Usuario.
   - **Escenarios BDD (`Given / When / Then`)**: Casos normales y casos borde (desconexión RTD, `BID/ASK == 0`, cambio de modo flotante, arrastre fuera de bordes).
   - **Plano Técnico (SDD)**: Archivos exactos a modificar, fórmulas matemáticas y estructuras de datos.
   - **Criterios de Aceptación (TDD)**: Condiciones medibles de éxito.
3. Si el cambio es estructural o arquitectónico, preséntale el plano al usuario para su validación antes de ejecutar cambios masivos.

### Paso 3: Ejecución Asistida (Codificación Acotada)
1. Modifica **únicamente** los archivos autorizados en la Spec.
2. Respeta todos los guardrails de [`AGENTS.md`](../../../AGENTS.md):
   - Cero dependencias NuGet externas.
   - Uso obligatorio de bloques `using` para objetos GDI+ (`Pen`, `SolidBrush`, `LinearGradientBrush`, `Font`, `GraphicsPath`) y `Dispose()` explícito en bucles de fuentes.
   - Uso obligatorio de `lock (_dataLock)` al leer o modificar las colas `_tapeTicksQueue` y `_optionsSnapshotsQueue`.
   - Mantener aislamiento STA y llamadas `InvokeRequired` / `BeginInvoke` en `FloatingHudForm`.
   - Mantener intactos los comentarios, contratos e invariantes existentes que no estén relacionados con tu cambio.
3. Si el cambio altera el modelo de dominio, las fórmulas, los parámetros o el pipeline de renderizado, actualiza [`specs/SYSTEM_SPEC.md`](../../../specs/SYSTEM_SPEC.md) para que la documentación viva evolucione a la par del código.

### Paso 4: Validación Automatizada
1. Ejecuta el script de validación SDD:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\validate-spec.ps1
   ```
2. Verifica que todos los checks (`[1/4]` a `[4/4]`) pasen en verde (`[PASS]`).
3. Si algún check falla, corrige el código ciñéndote a la Spec y vuelve a ejecutar el validador hasta obtener `RESULTADO SDD: VALIDACION APROBADA (0 errores)`.
4. Al finalizar, marca el estado de la Spec como `VERIFICADA` y tilda (`[x]`) todos los criterios de aceptación e invariantes verificados.

