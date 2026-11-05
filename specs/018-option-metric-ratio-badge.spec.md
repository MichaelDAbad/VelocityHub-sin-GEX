# SPEC-018: Indicador de Ratio Porcentual en Celdas de Opciones 0DTE

- **Estado**: `VERIFICADA`
- **Fecha**: 2026-11-05
- **Autor / Arquitecto**: Antigravity SDD Engine
- **Archivos Afectados**:
  - `VelocityHubIndicator.cs`
  - `specs/SYSTEM_SPEC.md`
  - `specs/018-option-metric-ratio-badge.spec.md`

---

## 1. Intención de Negocio (Agile / Propósito)

### Problema o Necesidad
El operador puede ver el flujo monetario total de cada métrica 0DTE (`KINETIC`, `GEX`, `DEX`, `VANNA`) y su color (azul o rojo), pero no dispone del porcentaje exacto de dominancia entre Calls y Puts directamente en la celda. Para saber si una métrica está al 55% o al 90%, el operador depende exclusivamente del cambio general de color o de la confluencia.

### Historia de Usuario
> **Como** operador cuantitativo que analiza opciones 0DTE en `VelocityHub-vX`,  
> **quiero** visualizar el porcentaje de ratio dominante en la parte superior derecha de cada celda de opciones con color azul para compras y rojo para ventas,  
> **para** evaluar numéricamente y al instante la intensidad exacta del sesgo institucional en cada una de las 4 griegas.

---

## 2. Comportamiento Esperado (BDD - Escenarios de Negocio)

### Escenario 1: Dominio de Compras (Calls >= 50%)
- **Dado (Given)** que una métrica (ej. `KINETIC`) tiene un Call Ratio de 0.85 (85% Calls y 15% Puts),
- **Cuando (When)** se renderiza la fila 2 del HUD en `RenderHud`,
- **Entonces (Then)** se dibuja `85%` en la esquina superior derecha de la celda con fuente `timeFont` y color azul `AskColor`.

### Escenario 2: Dominio de Ventas (Calls < 50%)
- **Dado (Given)** que una métrica (ej. `GEX`) tiene un Call Ratio de 0.18 (18% Calls y 82% Puts),
- **Cuando (When)** se renderiza la fila 2 del HUD en `RenderHud`,
- **Entonces (Then)** se dibuja `82%` en la esquina superior derecha de la celda con fuente `timeFont` y color rojo `BidColor` (Enfoque A dominante).

### Escenario 3: Equilibrio o Falta de Datos
- **Dado (Given)** que la métrica está en equilibrio (50/50) o sin datos RTD (`FLAT` / `NO VOL`),
- **Cuando (When)** se renderiza la celda,
- **Entonces (Then)** se dibuja `50%` (o `--%` si no hay datos) en color `Color.DarkGray`.

---

## 3. Plano Técnico (SDD - Contrato para la IA)

### 3.1 Geometría GDI+
- **Fuente**: `timeFont` (`Segoe UI Bold`, tamaño idéntico a los segundos de la cabecera).
- **Alineación Vertical**: `row2Y + labelOffsetY`.
- **Alineación Horizontal**: `hudX + colIdx * colWidth - cellPaddingX - ratioSize.Width`.
- **Color**:
  - Si `callRatio > 0.5f`: `AskColor` (Azul).
  - Si `callRatio < 0.5f`: `BidColor` (Rojo).
  - Si `callRatio == 0.5f`: `Color.DarkGray`.
- **Memoria**: Pincel `SolidBrush` liberado estrictamente con `using`.

---

## 4. Criterios de Aceptación (TDD / Verificación)

- [x] **CA-01**: Las 4 celdas de la fila de opciones muestran el ratio porcentual alineado a la derecha de su cabecera.
- [x] **CA-02**: El porcentaje usa color azul `AskColor` si dominan Calls y rojo `BidColor` si dominan Puts.
- [x] **CA-03**: No se altera la posición ni el dibujo de los valores monetarios ni de los nombres de métricas.
- [x] **CA-04**: El script `validate-spec.ps1` finaliza con 0 errores y compilación exitosa.
- [x] **CA-05**: El binario DLL se despliega en `C:\AMP Quantower\Settings\Scripts\Indicators\VelocityHub-vX.dll`.
