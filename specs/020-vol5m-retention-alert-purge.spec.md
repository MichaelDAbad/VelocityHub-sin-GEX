# SPEC-020: Retención completa de la cola de cinta (VOL 5m) con alertas activas

- **Estado**: `IMPLEMENTADA`
- **Fecha**: 2026-11-18
- **Autor / Arquitecto**: Antigravity
- **Archivos Afectados**: `VelocityHubIndicator.cs`, `specs/SYSTEM_SPEC.md`

---

## 1. Intención de Negocio

### Problema
Con alguna alerta activa (V1, V2 o Confluencia), `VOL / 5m` mostraba lo mismo que `VOL / 60s`. Dos instancias sobre el mismo símbolo daban valores distintos (9.1k sin alertas frente a 1.2k con alertas).

### Causa raíz
`EvaluateAlertsFromTimer` (timer de 500 ms, solo con alguna alerta activa) purgaba `_tapeTicksQueue` con un corte de máx(V1, V2), y Delta solo con la confluencia activa. Ese corte no incluía `HudAvgVolMinutes`, así que la cola nunca retenía más de 60 s y `RenderHud` no podía sumar 5 minutos.

> La llamada ocurre dentro de `lock (_dataLock)` (línea ~1196); no había problema de concurrencia.

### Historia de Usuario
> **Como** trader, **quiero** que `VOL / 5m` sume los 5 minutos completos tenga o no alertas activas, **para** que varias instancias muestren la misma lectura.

---

## 2. Comportamiento Esperado (BDD)

### Escenario 1: alerta activa
- **Dado** una alerta V1, V2 o de Confluencia activa,
- **Cuando** pasan más de 5 min con ticks,
- **Entonces** `VOL / 5m` suma los 5 min completos y es mayor o igual que `VOL / 60s`.

### Escenario 2: dos instancias
- **Dado** dos instancias del mismo símbolo, una con alertas y otra sin ellas,
- **Cuando** ambas llevan más de 5 min,
- **Entonces** `VOL / 5m` coincide (salvo redondeo de la `k`).

### Escenario 3: alertas sin cambios
- **Dado** cualquier alerta activa, **entonces** dispara con los mismos umbrales, sumas y cooldown que antes, porque cada suma filtra los ticks por su propio corte.

### Escenario 4: parámetro degenerado
- **Dado** `HudAvgVolMinutes <= 0`, **entonces** la retención es la mayor de V1, V2 y Delta, sin excepción.

---

## 3. Plano Técnico

- **Nuevo** `GetTapeRetentionSeconds()` = máx(V1, V2, Delta, AvgVol × 60). Es la fuente única del periodo de retención.
- **`EvaluateAlertsFromTimer`**: `oldestTapeCutoff = utcNow - GetTapeRetentionSeconds()`. El bucle de purga y el resto del método no cambian.
- **`OnSymbolNewLast`**: `maxWindowSeconds = GetTapeRetentionSeconds() + 5.0` (refactor sin cambio numérico).
- **`RenderHud`**: sin cambios (su corte ya era correcto).

### Invariantes
- [x] Sin NuGet.
- [x] Toda purga de `_tapeTicksQueue` sigue dentro de `lock (_dataLock)`.
- [x] Fórmulas KINETIC/GEX/DEX/VANNA, EMA, histéresis ATM, RTD y HUD flotante sin cambios.
- [x] Ninguna purga de `_tapeTicksQueue` recorta por debajo de `GetTapeRetentionSeconds()`.

---

## 4. Criterios de Aceptación

- [x] CA-01: `validate-spec.ps1` sin errores y DLL desplegada.
- [ ] CA-02: con una alerta activa, tras más de 5 min, `VOL / 5m` es distinto de `VOL / 60s` y coincide con una instancia sin alertas (prueba manual).
- [ ] CA-03: las alertas siguen disparando como antes (prueba manual).

