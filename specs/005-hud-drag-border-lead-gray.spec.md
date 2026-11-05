# SPEC-005: Contorno Color Plomo al Arrastrar HUD en Modo Gráfico y Modo Flotante

- **Estado**: `VERIFICADA`
- **Fecha**: 2026-11-01
- **Autor / Arquitecto**: Equipo de Arquitectura Cuantitativa
- **Archivos Afectados**:
  - [`VelocityHubIndicator.cs`](../VelocityHubIndicator.cs)
  - [`FloatingHudForm.cs`](../FloatingHudForm.cs)
  - [`specs/SYSTEM_SPEC.md`](SYSTEM_SPEC.md)

---

## 1. Intención de Negocio (Agile / Propósito)

### Problema o Necesidad
Actualmente, al hacer clic izquierdo sobre el HUD en el gráfico para modificar su posición, el contorno se ilumina en color azul celeste (`Color.FromArgb(220, 0, 180, 255)`), mientras que en el modo flotante fuera del gráfico (`FloatingHudForm`) el contorno no se ilumina al hacer clic/arrastrar la ventana. Se requiere unificar la retroalimentación visual en ambos modos cambiando el contorno activo a **color plomo** (`Color.FromArgb(220, 160, 165, 175)`) tanto en el gráfico como en el modo ventana flotante.

### Historia de Usuario
> **Como** trader cuantitativo usuario de `VelocityHub-vX` en Quantower,  
> **quiero** que al hacer clic y arrastrar el HUD (tanto dentro del gráfico como en modo flotante fuera del gráfico) su contorno se ilumine de color plomo,  
> **para** tener una confirmación visual sobria y uniforme de que el panel está en estado de reposicionamiento en cualquiera de los dos modos de visualización.

---

## 2. Comportamiento Esperado (BDD - Escenarios de Negocio)

### Escenario 1: Contorno color plomo al hacer clic/arrastrar el HUD en el gráfico
- **Dado (Given)** que `ShowHud == true` y `FloatingHud == false` (HUD renderizado en el lienzo del gráfico),
- **Cuando (When)** el usuario presiona el botón izquierdo del ratón sobre `_hudBounds` (`OnChartMouseDown`) y mantiene o arrastra el HUD (`_isDraggingHud == true`),
- **Entonces (Then)** `RenderHud` dibuja el contorno con grosor `2f` y color plomo `Color.FromArgb(220, 160, 165, 175)`, y al soltar el botón (`OnChartMouseUp`) restaura el borde de reposo de `1f`.

### Escenario 2: Contorno color plomo al hacer clic/arrastrar el HUD en modo flotante (`FloatingHudForm`)
- **Dado (Given)** que `ShowHud == true` y `FloatingHud == true` (`FloatingHudForm` activo fuera del gráfico),
- **Cuando (When)** el usuario presiona el botón izquierdo del ratón sobre el HUD flotante (fuera del botón de cierre `'x'`) para mover su posición mediante `WM_NCLBUTTONDOWN` (`HTCAPTION`),
- **Entonces (Then)** `_isDraggingHud` se activa inmediatamente antes del bucle modal Win32 de arrastre (`Invalidate()` + `Update()`), iluminando el contorno completo de `2f` en color plomo `Color.FromArgb(220, 160, 165, 175)` sin recorte por la `Region` de la ventana, y al soltar el clic se desactiva `_isDraggingHud` y se repinta el borde en estado de reposo.

---

## 3. Plano Técnico (SDD - Contrato para la IA)

### 3.1 Componentes y Estructuras de Datos
- **Parámetros de Entrada (`[InputParameter]`)**:
  - Sin cambios.
- **Modelos y Campos Internos**:
  - En [`VelocityHubIndicator.cs`](../VelocityHubIndicator.cs): `_isDraggingHud` pasa de `private bool` a `internal volatile bool _isDraggingHud` para compartir el estado de arrastre de forma segura con [`FloatingHudForm.cs`](../FloatingHudForm.cs).
- **Fórmulas / Algoritmos Exactos**:
  - Color y grosor del borde en `RenderHud` (tanto en modo normal como en modo flotante):
    - Por defecto en reposo: grosor `1.5f`, `BorderColor = Color.FromArgb(173, 173, 173)` (`#ADADAD`) con canal alfa `150 * (HudOpacity / 100f)` (en lugar del `51` anterior que era 80% transparente).
    - Al hacer clic/arrastrar (`_isDraggingHud == true`): grosor `2f`, iluminado en color plomo `Color.FromArgb(220, 160, 165, 175)`.
  - En modo flotante (`isFloating == true`), el trazado del borde se realiza sobre un rectángulo interno con margen de `1f` (`new RectangleF(hudRect.X + 1f, hudRect.Y + 1f, Math.Max(1f, hudRect.Width - 2f), Math.Max(1f, hudRect.Height - 2f))`) para evitar que `Form.Region` recorte la mitad exterior del trazo de `2px` en los bordes derecho e inferior.
  - En [`FloatingHudForm.cs`](../FloatingHudForm.cs) (`OnMouseDown`):
    - Activar `_indicator._isDraggingHud = true; Invalidate(); Update();` antes de `ReleaseCapture()` y `SendMessage(Handle, WM_NCLBUTTONDOWN, HTCAPTION, 0)`.
    - En bloque `finally`, restaurar `_indicator._isDraggingHud = false;` e invocar `Invalidate()`.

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
- [x] CA-03: al arrastrar/hacer clic en el HUD en modo gráfico, el contorno usa color plomo `Color.FromArgb(220, 160, 165, 175)` con grosor `2f`
- [x] CA-04: al arrastrar/hacer clic en el HUD en modo flotante (`FloatingHudForm`), el contorno se ilumina del mismo color plomo `Color.FromArgb(220, 160, 165, 175)` y vuelve a reposo al soltar el ratón

