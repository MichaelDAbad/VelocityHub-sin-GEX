# SPEC-017: Banda de Retención por Histéresis en Confluencia de Opciones (Anti-Flicker)

- **Estado**: `VERIFICADA`
- **Fecha**: 2026-11-05
- **Autor / Arquitecto**: Antigravity SDD Engine
- **Archivos Afectados**:
  - `VelocityHubIndicator.cs`
  - `specs/SYSTEM_SPEC.md`
  - `specs/017-confluence-hysteresis-retention-band.spec.md`

---

## 1. Intención de Negocio (Agile / Propósito)

### Problema o Necesidad
La confluencia de opciones evaluaba un umbral binario estricto (80%). Cuando el mercado está en fuerte tendencia alcista o bajista pero una sola métrica de opciones retrocede momentáneamente a 78% o 75%, el cuadro dinámico del HUD se apagaba inmediatamente, produciendo parpadeo (*flicker*) molesto y transmitiendo una falsa pérdida de señal al operador.

### Historia de Usuario
> **Como** operador intradía de futuros y opciones con `VelocityHub-vX`,  
> **quiero** que la confluencia de opciones incorpore una banda de retención por histéresis (activando al 80% y manteniéndose activa mientras no caiga por debajo del 70%),  
> **para** disponer de una lectura visual y acústica sólida y continua del sesgo institucional, libre de parpadeos espurios y con invalidación inmediata si la cinta se revierte.

---

## 2. Comportamiento Esperado (BDD - Escenarios de Negocio)

### Escenario 1: Activación y Retención con Histéresis
- **Dado (Given)** que `ConfluenceThreshold = 80%` y `ConfluenceRetentionThreshold = 70%`,
- **Cuando (When)** las 4 métricas superan el 80% alcista (`Kinetic`, `Gex`, `Dex`, `Vanna >= 80%`),
- **Entonces (Then)** la confluencia se activa (fondo azul y alerta) y se mantiene activa incluso si una o más métricas retroceden a 74%, siempre que ninguna caiga por debajo del 70% de retención.

### Escenario 2: Desactivación por Caída de Flujo de Opciones
- **Dado (Given)** que la confluencia alcista está retenida activamente,
- **Cuando (When)** alguna de las 4 métricas cae por debajo del 70%,
- **Entonces (Then)** la confluencia se desactiva y el fondo vuelve a su color base.

### Escenario 3: Invalidación Inmediata por Giro en la Cinta
- **Dado (Given)** que la confluencia alcista está retenida activamente con las opciones > 70%,
- **Cuando (When)** entra una venta agresiva en cinta y `deltaSum <= 0.0`,
- **Entonces (Then)** el fondo azul se apaga en el mismo milisegundo, protegiendo al operador de giros inmediatos en el subyacente.

---

## 3. Plano Técnico (SDD - Contrato para la IA)

### 3.1 Parámetros y Campos
- **Nuevo Parámetro**:
  - `ConfluenceRetentionThreshold` (SortIndex `92`, rango `60.0` a `75.0`, paso `5.0`, decimales `0`, defecto `70`).
- **Campos de Estado de Histéresis**:
  - `_isBullishConfluenceRetained` (`bool`): Indica si la retención alcista está activa.
  - `_isBearishConfluenceRetained` (`bool`): Indica si la retención bajista está activa.

### 3.2 Fórmulas
- $T_{entry} = \text{ConfluenceThreshold} / 100.0$.
- $T_{exit} = \min(\text{ConfluenceRetentionThreshold}, \text{ConfluenceThreshold} - 5) / 100.0$.
- **Alcista**:
  - Si no retenido: `kinetic >= Tentry && gex >= Tentry && dex >= Tentry && vanna >= Tentry`.
  - Si retenido: `kinetic >= Texit && gex >= Texit && dex >= Texit && vanna >= Texit`.
- **Bajista**:
  - Si no retenido: `kinetic <= (1 - Tentry) && gex <= (1 - Tentry) && dex <= (1 - Tentry) && vanna <= (1 - Tentry)`.
  - Si retenido: `kinetic <= (1 - Texit) && gex <= (1 - Texit) && dex <= (1 - Texit) && vanna <= (1 - Texit)`.

---

## 4. Criterios de Aceptación (TDD / Verificación)

- [x] **CA-01**: Parámetro `ConfluenceRetentionThreshold` expuesto en Quantower en rango 60..75 con paso 5 y defecto 70.
- [x] **CA-02**: El estado de confluencia alcista/bajista persiste mientras no baje de $T_{exit}$.
- [x] **CA-03**: El script `validate-spec.ps1` finaliza con 0 errores y compilación exitosa.
- [x] **CA-04**: El artefacto DLL se despliega en `C:\AMP Quantower\Settings\Scripts\Indicators\VelocityHub-vX.dll`.
