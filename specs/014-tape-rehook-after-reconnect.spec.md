# SPEC-014: Re-enganche de cinta (`Symbol.NewLast`) tras reconexión o reinicio

- **Estado**: `IMPLEMENTADA`
- **Fecha**: 2026-11-04
- **Archivos Afectados**: `VelocityHubIndicator.cs`

## 1. Problema
Tras una caída de internet o al reabrir Quantower, las opciones (RTD) se recuperan pero DELTA/VOL quedan en 0. La instancia `Symbol` a la que se suscribió el indicador puede quedar obsoleta y dejar de emitir `NewLast`. `EnsureTapeHooked` solo comparaba referencias y nunca detectaba la cinta muerta.

## 2. BDD
- **Dado** el indicador enganchado a un `Symbol`, **cuando** pasan más de 15 s sin ticks (reconexión o reinicio), **entonces** se re-resuelve el símbolo vivo (`Core.Instance.GetSymbol(symbol.CreateInfo())`) y se re-engancha `NewLast`, con un mínimo de 10 s entre re-enganches.
- **Dado** que cambia la instancia de símbolo activa, **entonces** se re-engancha de inmediato.
- **Dado** un mercado con ticks normales, **entonces** no hay re-enganches repetidos.

## 3. Plano
- `_lastTapeTickUtcTicks` se actualiza en `OnSymbolNewLast` con `Interlocked`.
- `GetActiveSymbol`, `ResolveLiveSymbol`, `HookTape` y `EnsureTapeHooked` con watchdog.
- Sin cambios en las colas ni en `lock (_dataLock)`.

## 4. Criterios de Aceptación
- [x] CA-01: `validate-spec.ps1` sin errores.
- [ ] CA-02: tras cortar y restaurar internet, DELTA/VOL vuelven a moverse en menos de ~30 s.
- [ ] CA-03: tras cerrar y reabrir Quantower, DELTA/VOL se actualizan sin intervención.

