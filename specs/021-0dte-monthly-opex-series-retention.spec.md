# SPEC-021: Retención de serie semanal activa (SPXW/NDXP) en vencimiento mensual 0DTE (Monthly OPEX)

- **Estado**: `IMPLEMENTADA`
- **Fecha**: 2026-11-20
- **Autor / Arquitecto**: Antigravity
- **Archivos Afectados**: `OptionSymbolBuilder.cs`

---

## 1. Intención de Negocio (Agile / Propósito)

### Problema o Necesidad
En los terceros viernes de cada mes (Monthly OPEX), el constructor de contratos de opciones (`OptionSymbolBuilder.BuildSymbol`) conmutaba la raíz del símbolo de `SPXW` a `SPX` y de `NDXP` a `NDX`.
Las opciones mensuales estándar `.SPX` son de liquidación matutina (**AM-settled**) y dejan de cotizar y negociarse el jueves por la tarde. Las opciones 0DTE que se negocian activamente durante toda la sesión del viernes intradía corresponden a la serie semanal (**PM-settled**) bajo el identificador **`SPXW`** (y **`NDXP`** para NDX). Al solicitar `.SPX` a ThinkOrSwim (`Tos.RTD`), el servidor devuelve volumen y flujo en cero (`0`).

### Historia de Usuario
> **Como** trader intradía de `VelocityHub-sin-GEX`,  
> **quiero** que el motor de opciones se suscriba consistentemente a los contratos activos de negociación 0DTE (`SPXW` / `NDXP`) todos los días hábiles del año,  
> **para** que las métricas de flujo de opciones se calculen sin interrupción durante las sesiones de vencimiento mensual (Monthly OPEX).

---

## 2. Comportamiento Esperado (BDD - Escenarios de Negocio)

### Escenario 1: Cotización de opciones 0DTE en el 3er viernes de mes (Monthly OPEX)
- **Dado (Given)** que hoy es el tercer viernes de mes y el subyacente es `SPX` (o `NDX`),
- **Cuando (When)** `OptionSymbolBuilder.BuildSymbol` construye la cadena de strikes para la expiración 0DTE de hoy,
- **Entonces (Then)** genera los símbolos preservando el prefijo activo semanal (`.SPXW{yyMMdd}[C|P]{strike}`) sin mutar la raíz a `SPX`.

### Escenario 2: Cotización de opciones en cualquier otro día de la semana
- **Dado (Given)** que hoy es lunes, martes, miércoles, jueves o un viernes ordinario,
- **Cuando (When)** `BuildSymbol` genera los contratos,
- **Entonces (Then)** mantiene la raíz `.SPXW` / `.NDXP`, comportándose de forma 100% idéntica al comportamiento previo.

---

## 3. Plano Técnico (SDD - Contrato para la IA)

### 3.1 Componentes y Estructuras de Datos
- **`OptionSymbolBuilder.BuildSymbol`**:
  - Se suprime la reasignación condicional `if (IsMonthly(expDate)) { if (symbolRoot == "SPXW") ... }`.
  - La raíz `symbolRoot` se deriva limpiamente de `preset.SymbolPrefix` (o `preset.Underlying`).
  - La función `IsMonthly(DateTime exp)` se preserva como método auxiliar.

---

## 4. Criterios de Aceptación y Validación (TDD / Verificación)

- [ ] CA-01: `BuildSymbol(SPX, expDate, strike, Call)` genera `.SPXW{yyMMdd}C{strike}` en fecha de vencimiento mensual.
- [ ] CA-02: `.\scripts\validate-spec.ps1` finaliza con código de salida 0.
