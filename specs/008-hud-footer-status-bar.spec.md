# SPEC-008: Barra de Estado Inferior en el HUD (Footer Status Bar)

- **Estado**: `VERIFICADA`
- **Fecha**: 2026-11-02
- **Autor / Arquitecto**: Antigravity & Lead Quantitative Architect
- **Archivos Afectados**:
  - [`VelocityHubIndicator.cs`](VelocityHubIndicator.cs)
  - [`FloatingHudForm.cs`](FloatingHudForm.cs)
  - [`specs/SYSTEM_SPEC.md`](specs/SYSTEM_SPEC.md)

---

## 1. Intención de Negocio (Agile / Propósito)

### Problema o Necesidad
El trader institucional necesita confirmar visualmente en tiempo real dos piezas críticas de telemetría sin distraerse de los números grandes de velocidad de cinta ni ocupar espacio de las celdas principales:
1. **Configuración activa**: Qué instrumento del gráfico está enlazado a qué subyacente de opciones TOS y qué strike ATM está seleccionado (ej. `MES → SPY · ATM 5850`, sin la etiqueta redundante `0DTE`).
2. **Estado de conexión y salud RTD**: Monitorear continuamente si ThinkOrSwim está conectado, cuántos tópicos están activos, si los datos están frescos o congelados, o si el motor está reconectando tras una caída.

### Historia de Usuario
> **Como** trader cuantitativo que opera con `VelocityHub-vX` en Quantower,  
> **quiero** una barra de pie de página (*Footer Status Bar*) integrada en la base del HUD,  
> **para** tener visibilidad inmediata de la correlación de instrumentos y la salud de la conexión TOS RTD sin sacrificar el tamaño, estilo ni proporciones de las celdas de cinta y opciones.

---

## 2. Comportamiento Esperado (BDD - Escenarios de Negocio)

### Escenario 1: Operación normal con conexión TOS saludable
- **Dado** que `VelocityHub-vX` está activo en el gráfico con `ShowOptionsRow = true`,
- **Cuando** se renderiza el HUD (en el gráfico o en la ventana flotante),
- **Entonces** se añade una sección inferior compacta (`footerHeight = 28f * scale`):
  - Lado izquierdo: `{ChartSymbol} → {GexUnderlying} · ATM {CurrentAtmStrike}` en gris neutro (`#A0A5AF`).
  - Lado derecho: `● TOS ({TopicCount} top) · {sec:0.0}s` en color verde esmeralda (`#00DC78`).
  - Tipografía `Segoe UI` con tamaño base `11f * scale` (`Math.Max(6f, 11f * scale)`).
  - La barra de delta direction bar se preserva en el borde inferior.

### Escenario 2: Desconexión o reconexión de ThinkOrSwim
- **Dado** que ThinkOrSwim se cierra o cae la conexión RPC,
- **Cuando** el cliente entra en el ciclo de auto-reconexión continua (SPEC-007),
- **Entonces** el lado derecho del footer muestra inmediatamente `○ Reconnecting (2s)...` en rojo vivo (`#FF3C3C`), actualizándose en cuanto el servicio reconecte a `● Syncing strikes...` (naranja) y luego a `● TOS ({count} top)` (verde).

### Escenario 3: Opciones inactivas (`ShowOptionsRow = false`)
- **Dado** que el usuario desactiva la fila de opciones en la configuración,
- **Cuando** se dibuja el HUD con una sola fila de cinta,
- **Entonces** el footer muestra `{ChartSymbol} · Tape Only` a la izquierda y `○ Options Off` a la derecha, preservando la coherencia visual.

---

## 3. Plano Técnico (SDD - Contrato para la IA)

### 3.1 Componentes y Modificaciones
1. **[`VelocityHubIndicator.cs`](VelocityHubIndicator.cs)**:
   - En `RenderHud(...)`:
     - Calcular `baseHudHeight = ShowOptionsRow ? ((float)HudHeight * scale) : ((float)HudHeight / 2f * scale)`.
     - Definir `float footerHeight = 28f * scale;`.
     - `float hudHeight = baseHudHeight + footerHeight;`.
     - `float rowHeight = baseHudHeight / (ShowOptionsRow ? 2f : 1f);` para garantizar que las filas 1 y 2 conserven el 100% de su espacio, escala y tipografía.
     - Separadores verticales terminan en `hudY + baseHudHeight - 5f * scale`.
     - Separador horizontal del footer en `hudY + baseHudHeight`.
     - Renderizar texto izquierdo y derecho con `Segoe UI` tamaño `Math.Max(6f, 11f * scale)`.
     - Renderizar barrita de delta en `hudY + hudHeight - 4f * scale` con altura `2f * scale`.
2. **[`FloatingHudForm.cs`](FloatingHudForm.cs)**:
   - En `UpdateSize()`:
     - Calcular `float footerHeight = 28f * scale;`.
     - `int h = (int)Math.Ceiling((_indicator.ShowOptionsRow ? (_indicator.HudHeight * scale) : (_indicator.HudHeight / 2f * scale)) + footerHeight);`.
     - La máscara de esquinas redondeadas (`Region`) y el botón `✕` de cierre flotante se ajustan automáticamente.

### 3.2 Invariantes y Guardrails
- [x] **Cero dependencias externas**: Sin paquetes NuGet.
- [x] **Sincronización de datos**: Acceso seguro a `_rtdClient` y `_currentAtmStrike`.
- [x] **Gestión GDI+**: Todos los `Font`, `Pen` y `Brush` en el footer están protegidos con `using`.
- [x] **Preservación total de estilos**: Se conservan los bordes gris plomo (`#ADADAD`), fondo oscuro, auto-fit de números y drag & drop.

---

## 4. Criterios de Aceptación y Validación (TDD / Verificación)

- [x] CA-01: `powershell -ExecutionPolicy Bypass -File .\scripts\validate-spec.ps1` termina con código 0.
- [x] CA-02: El binario `VelocityHub-vX.dll` se compila y se despliega limpiamente en Quantower.
- [x] CA-03: El footer muestra la configuración `{ChartSymbol} → {GexUnderlying} · ATM {Strike}` sin el término `0DTE`.
- [x] CA-04: El estado de conexión TOS RTD refleja `● TOS ({count} top)`, `● Syncing strikes...`, `▲ TOS (stale)` u `○ Reconnecting (2s)...` con su respectivo código de color.
- [x] CA-05: Se mantienen idénticas las proporciones y tamaños de las filas 1 y 2.
