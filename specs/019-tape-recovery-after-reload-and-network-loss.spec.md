# SPEC-019: Resiliencia de la cinta (`Symbol.NewLast`) ante recarga de gráfico, cambio de timeframe/símbolo y pérdida de red

- **Estado**: `VERIFICADA` (todos los criterios verificados en Quantower)
- **Fecha**: 2026-11-11
- **Autor / Arquitecto**: Antigravity
- **Archivos Afectados**: `VelocityHubIndicator.cs`, `FloatingHudForm.cs` (solo log de diagnóstico), `specs/SYSTEM_SPEC.md`
- **Reemplaza parcialmente**: SPEC-014 (`ResolveLiveSymbol`) y completa SPEC-012 / SPEC-015.
- **Uso como guía**: la sección 5 es una receta reutilizable para cualquier indicador de Quantower que lea la cinta.

---

## 1. Intención de Negocio

### Problema
Tras cambiar el timeframe, cambiar el símbolo, recargar el gráfico o perder internet, la fila 1 (DELTA / VOL) quedaba en 0 hasta reiniciar Quantower. Además el HUD del gráfico dejaba de poder arrastrarse y el pie mostraba siempre el primer símbolo. La fila 2 (`Tos.RTD`, COM) sí se recuperaba, porque no depende del ciclo de vida de Quantower.

### Historia de Usuario
> **Como** trader, **quiero** que DELTA/VOL se reanuden solos tras cambiar timeframe o símbolo o tras reconectar, y que el HUD refleje el instrumento actual, **para** no reiniciar Quantower.

---

## 2. Hechos verificados sobre Quantower (v1.146.7)

Se obtuvieron con un log de diagnóstico por instancia (ver sección 7), no por suposición.

| # | Hecho | Evidencia |
| :-- | :-- | :-- |
| H1 | Quantower llama `OnClear()` y luego `Dispose()` sobre la **misma instancia** y **sigue usándola** (`OnPaintChart`, etc.) **sin volver a llamar `OnInit()`**. | `i3 OnClear` → `i3 Dispose` → `i3 Mouse hooked` (log 21:20:05) |
| H2 | Tras `base.Dispose()`, `Symbol` y `HistoricalData` son `null`. `OnUpdate` deja de llegar. | `Symbol# Hist#` vacíos en el log |
| H3 | `Symbol.NewLast` **sí** sigue emitiendo ticks después de `Dispose` si se mantiene el enganche al objeto `Symbol`. | `newLast` creciendo tras `Dispose` |
| H4 | `Core.Instance.GetSymbol(symbol.CreateInfo())` devuelve una instancia de catálogo sin suscripción de cotizaciones: nunca emite `NewLast`. | SPEC-015 y causa raíz 1 |
| H5 | `Symbol.Subscribe(...)` **no existe** en la API v1.146.7. `IChart` no expone el símbolo. | error CS1061 |
| H6 | El objeto de gráfico concreto tiene una propiedad pública `Instrument` de tipo `Symbol` que sigue los cambios de instrumento, accesible por reflexión. | reflexión sobre `TradingPlatform.PresentationLayer.Plugins.dll` |
| H7 | Pueden coexistir varias instancias (varios gráficos). Una instancia sin pintar no purga su cola. | `queue=1192` creciendo en `i2` |
| H8 | `UpdateType` por defecto no garantiza `OnUpdate(NewTick)`. Se fija en `OnTick`. | `updateType=OnTick` |

---

## 3. Causas raíz

1. **`ResolveLiveSymbol` (regresión de SPEC-015)**: tras `OnClear` o 15 s sin ticks, el indicador se enganchaba a un símbolo de catálogo (H4) y quedaba mudo para siempre.
2. **`Dispose` destructivo (H1+H2)**: `GetActiveSymbol()` devolvía `null` y `EnsureTapeHooked` salía en silencio. Sin símbolo, nunca re-enganchaba.
3. **Enganche de ratón solo en `OnInit`**: `EnsureChartMouseHooked` (declarado en SPEC-015) no existía; tras H1 los eventos de ratón se perdían.
4. **Símbolo recordado sin fuente viva**: al cachear el último símbolo, el pie y la cinta quedaban en el instrumento original tras un cambio de símbolo.
5. **Cola sin purga fuera de `RenderHud` (H7)**: una instancia no pintada acumulaba ticks sin límite.

---

## 4. Comportamiento Esperado (BDD)

### Escenario 1: cambio de timeframe / recarga
- **Dado** el indicador con cinta fluyendo, **cuando** Quantower llama `OnClear()` y `Dispose()` sin `OnInit()`,
- **Entonces** la cola se vacía, el indicador se re-engancha al símbolo del gráfico y DELTA/VOL vuelven a llenarse desde cero.

### Escenario 2: cambio de símbolo
- **Dado** que el gráfico cambia de `MESZ26` a `MNQZ26`, **cuando** `EnsureIndicatorHealthy` detecta el nuevo `CurrentChart.Instrument`,
- **Entonces** se desengancha el anterior, se vacía la cola, se engancha el nuevo y el pie muestra el nombre nuevo.

### Escenario 3: pérdida y retorno de internet
- **Dado** que no llegan ticks por más de 15 s, **cuando** actúa el watchdog,
- **Entonces** re-engancha `NewLast` sobre el símbolo activo (mínimo 10 s entre intentos) y, al volver el feed, DELTA/VOL se reanudan.

### Escenario 4: `NewLast` mudo con el gráfico vivo
- **Dado** que `OnUpdate(NewTick)` llega y `NewLast` lleva más de 3 s mudo, **entonces** se encola una estimación (volumen por incremento de barra, signo por regla de tick).

### Escenario 5: instancia no pintada
- **Dado** un gráfico oculto o una instancia sin `RenderHud`, **cuando** llegan ticks, **entonces** la cola se acota en `OnSymbolNewLast` al mayor de todos los intervalos más 5 s.

### Escenario 6: ratón
- **Dado** cualquier recarga, **entonces** `MouseDown/Move/Up` quedan enganchados al gráfico actual exactamente una vez.

---

## 5. Receta reutilizable para otros indicadores que leen la cinta

1. **Trata `Dispose()` como no terminal (H1).** No uses `Dispose` como señal de "el indicador desapareció". Haz idempotente todo lo que se reconstruye y evita `null` fatales.
2. **Un único `EnsureHealthy()` llamado desde `OnInit`, `OnUpdate`, `OnPaintChart` y `OnClear`.** Debe tolerar `Symbol == null` y no lanzar excepciones.
3. **Fuente del símbolo, en este orden:** `Symbol` → `HistoricalData?.Symbol` → `CurrentChart.Instrument` (reflexión, con la `PropertyInfo` en caché y `try/catch`) → último símbolo recordado.
4. **Nunca uses `Core.Instance.GetSymbol(...)` para enganchar `NewLast` (H4).**
5. **Engancha por referencia y de forma idempotente:** `-=` antes de `+=`. Compara por referencia con `ReferenceEquals(_subscribedSymbol, active)`.
6. **Al cambiar el nombre del instrumento, vacía las estructuras de ticks** (bajo el mismo `lock`).
7. **Watchdog de inactividad (15 s) solo re-engancha; no cambia de símbolo ni suscribe.**
8. **Respaldo opcional:** `UpdateType = OnTick` y `OnUpdate(NewTick)` con estimación, solo si `NewLast` está mudo.
9. **Engancha ratón de forma idempotente por gráfico** (`_hookedChart`) en cada ciclo de salud, nunca solo en `OnInit`.
10. **Acota las colas en la ingesta**, no solo en el render.
11. **Separa los enganches ligeros (cinta, ratón) del bloqueo pesado** (RTD, ventanas): un cuelgue ahí no debe impedir recuperar la cinta.
12. **Deja diagnóstico desactivado por defecto** y activable por variable de entorno.

### Anti-patrones que se probaron y fallaron
- Re-enganchar la misma instancia con `-=/+=` sin comprobar si es la correcta.
- Volver a resolver el símbolo por el catálogo del `Core`.
- Asumir que `OnInit` se vuelve a ejecutar tras una recarga.
- Asumir que `Dispose` es final.

---

## 6. Plano Técnico (resumen de cambios)

- **Eliminado**: `ResolveLiveSymbol`, `_hookedSourceSymbol`.
- **`GetActiveSymbol()`**: cadena de la receta + `_lastKnownSymbol` + `GetChartInstrumentSymbol()` (reflexión).
- **`HookTape(Symbol)`**: desengancha el anterior, vacía la cola si cambia el nombre, engancha el nuevo y actualiza `_lastKnownSymbolName`.
- **`EnsureTapeHooked()`**: re-engancha si no hay enganche o cambió la referencia; watchdog de 15 s.
- **`EnsureChartMouseHooked()`** y `_hookedChart`; `Dispose` desengancha desde `_hookedChart`.
- **`EnsureIndicatorHealthy()`**: primero `_hookLock` (ratón + cinta), después `_healthLock` (ventana flotante, RTD) con `_healthStage` y aviso `HEALTH LOCK BUSY`.
- **Constructor**: `UpdateType = IndicatorUpdateType.OnTick`.
- **`OnUpdate`**: `TryIngestFallbackTick` (solo con `NewLast` mudo).
- **`OnSymbolNewLast`**: purga por ingesta bajo `lock (_dataLock)`.
- **`OnClear`**: vacía colas, resetea `_lastTapeTickUtcTicks` y el estado del respaldo.
- **`StartFloatingHud`**: no ejecuta `Application.Run` si el formulario ya está dispuesto.
- **Diagnóstico** (`VELOCITYHUB_TAPE_DIAG=1`): líneas `[TAPE] iN …` en `%TEMP%\VelocityHub_Debug.log`.

### Invariantes preservadas
- [x] Sin paquetes NuGet.
- [x] `lock (_dataLock)` en toda lectura/escritura de `_tapeTicksQueue`.
- [x] Hilo STA y `InvokeRequired/BeginInvoke` del HUD flotante intactos.
- [x] `TosRtdClient` sin modificar.
- [x] Fórmulas, EMA e histéresis ATM sin cambios.

---

## 7. Diagnóstico

- Activar: variable de entorno `VELOCITYHUB_TAPE_DIAG=1` y reiniciar Quantower.
- Líneas: `ctor`, `OnInit`, `OnClear (queue had N)`, `Dispose`, `Mouse hooked`, `first OnPaintChart`, `HookTape -> SYM #hash`, `Symbol changed A -> B`, `HEALTH LOCK BUSY`, y cada 10 s `sym= active# Symbol# Hist# hooked# newLast= onUpdate= onUpdateTick= fallback= sinceLastNewLast= queue=`.
- Lectura clave: `Symbol#` vacío con `newLast` creciendo = patrón H1/H2 funcionando.

---

## 8. Criterios de Aceptación

- [x] CA-01: `validate-spec.ps1` sin errores.
- [x] CA-02: `ResolveLiveSymbol` no existe.
- [x] CA-03: tras cambiar timeframe, DELTA/VOL se reinician y se vuelven a llenar (verificado por el usuario).
- [x] CA-04: tras cortar y restaurar internet, DELTA/VOL se reanudan (verificado por el usuario con la versión final).
- [x] CA-05: tras cambiar de símbolo, la cinta y el pie corresponden al símbolo nuevo (verificado por el usuario y por el log).
- [x] CA-06: la cola de ticks queda acotada aunque la instancia no se pinte.

---

## 9. Lecciones del proceso

- **Los parches basados en suposiciones (SPEC-012/014/015) no resolvieron el problema; el log por instancia sí.** Instrumentar primero habría ahorrado varias iteraciones.
- **Incidente de codificación:** un reemplazo de texto con `Get-Content`/`Set-Content` de PowerShell 5 sobre un `.cs` UTF-8 sin BOM duplicó la codificación de los acentos. Al editar archivos con acentos, usa `[IO.File]::ReadAllText/WriteAllText` con `UTF8Encoding($false)`, nunca `Set-Content -Encoding UTF8` sin comprobar.
- **El editor puede conservar un búfer viejo.** Tras una reparación en disco, hay que usar *Revert File* antes de guardar.
