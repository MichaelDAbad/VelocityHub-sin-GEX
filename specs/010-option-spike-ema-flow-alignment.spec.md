# SPEC-010: Alineación Cuantitativa de la EMA de Flujo y Detección de Picos (Spike ⚡)

- **Estado**: `VERIFICADA`
- **Fecha**: 2026-11-03
- **Autor / Arquitecto**: Antigravity & Lead Quantitative Architect
- **Archivos Afectados**:
  - [`VelocityHubIndicator.cs`](VelocityHubIndicator.cs)
  - [`specs/SYSTEM_SPEC.md`](specs/SYSTEM_SPEC.md)

---

## 1. Intención de Negocio (Agile / Propósito)

### Problema o Necesidad
El indicador `VelocityHub-vX` incluye un detector visual de picos de opciones (símbolo `⚡`) en las 4 métricas de la Fila 2 (`KINETIC`, `GEX`, `DEX`, `VANNA`). Actualmente presenta dos fallos matemáticos acoplados:
1. **Falso positivo masivo al arrancar**: Al inicializar la cadena de 31 strikes, se encolaba una instantánea con ceros antes de que ThinkOrSwim RTD devolviera las cotizaciones iniciales. Al llegar los datos del día (ej. $17,402M en GEX), la diferencia contra cero simulaba un estallido masivo instantáneo, activando el trueno `⚡` falsamente en todas las celdas.
2. **Inhibición permanente del trueno durante la sesión**: La EMA (`KineticEma`, `GexEma`, etc.) se calculaba sobre la **exposición total acumulada de toda la jornada**, mientras que el valor mostrado en el HUD evalúa la **tasa de cambio en la ventana de 60 segundos** (`totalFlow`). Comparar un flujo de 60s (del orden de $5M-$20M) contra el 115% de todo el volumen diario acumulado ($1.15 \times \$17,402\text{M} = \$20,012\text{M}$) volvía matemáticamente inalcanzable volver a encender el rayo `⚡` durante el resto de la sesión.

### Historia de Usuario
> **Como** trader institucional que opera en base a la aceleración de opciones 0DTE,  
> **quiero** que la EMA de cada métrica suavice la tasa de flujo real de la ventana de tiempo y que el arranque establezca una línea base limpia sin ceros espurios,  
> **para** que el rayo `⚡` alerte fielmente ante verdaderos picos o ráfagas institucionales durante la sesión y no dispare falsas alarmas al iniciar.

---

## 2. Comportamiento Esperado (BDD - Escenarios de Negocio)

### Escenario 1: Arranque limpio y establecimiento de línea base
- **Dado** que el indicador arranca o se suscribe a una nueva cadena de 31 strikes (`ATM ± 15`),
- **Cuando** `OnOptionsPollTimerElapsed` evalúa las sumas y ThinkOrSwim aún no ha transmitido cotizaciones (`sum == 0.0`),
- **Entonces** no se encola ninguna muestra espuria de ceros; al llegar el primer conjunto de datos reales, se establece como la línea base inicial con flujo cero y la EMA inicializa limpia sin disparar el rayo `⚡`.

### Escenario 2: Detección dinámica de Spike (`⚡`) durante la sesión
- **Dado** que el mercado transcurre con un flujo de opciones estable en la ventana configurada (ej. 60s) con una EMA de $10M,
- **Cuando** entra un barrido o bloque institucional que eleva la tasa de cambio de 60 segundos a $15M (> $11.5M),
- **Entonces** `FormatOptionMetricCell` detecta `totalFlow > emaBaseline * 1.15`, añade el sufijo ` ⚡` e ilumina la celda en verde brillante (`Color.FromArgb(255, 0, 220, 100)`) o rojo brillante (`Color.FromArgb(255, 255, 80, 80)`), apagándose automáticamente una vez que el flujo regresa a la media.

---

## 3. Plano Técnico (SDD - Contrato para la IA)

### 3.1 Componentes y Estructuras de Datos
1. **[`VelocityHubIndicator.cs`](VelocityHubIndicator.cs)**:
   - **Barrera de Inicialización de Cadena (`_isChainBaselineEstablished` y `_chainSubscribedTimeUtc`)**:
     ThinkOrSwim transmite los 372 tópicos de la cadena de forma asíncrona por fragmentos durante los primeros 2 a 3 segundos. Si se crea una instantánea con solo 5 strikes recibidos y al siguiente ciclo llegan los otros 26 strikes, la resta simula un estallido falso (ej. $2072.2M).
     Se implementa una barrera de sincronización:
     - Durante la recepción (`populatedStrikes < 70%` y `< 3s`), el footer indica `● Syncing strikes...` y no se calculan deltas.
     - Al completar la recepción inicial, se establece la **primera instantánea como línea base (`baselineSnapshot`)** conteniendo la cadena completa, con deltas iniciales en cero y sin encolar muestras intermedias asimétricas.
   - **Tasa de Flujo para EMA**: Identificar el snapshot de referencia en `_optionsSnapshotsQueue` correspondiente a la ventana de cada métrica (`kineticRef`, `gexRef`, `dexRef`, `vannaRef`).
   - Definir `kineticTotal`, `gexTotal`, `dexTotal` y `vannaTotal` como el delta de flujo de la ventana respecto a la referencia:
     $$\text{kineticTotal} = \max(0, (\text{kineticCallSum} + \text{kineticPutSum}) - (\text{ref.KineticCall} + \text{ref.KineticPut}))$$
   - Mantener la fórmula exacta de suavizado exponencial exigida por el guardrail:
     ```csharp
     currentSnapshot.KineticEma = 0.1 * kineticTotal + 0.9 * previousSnapshot.KineticEma;
     currentSnapshot.GexEma = 0.1 * gexTotal + 0.9 * previousSnapshot.GexEma;
     currentSnapshot.DexEma = 0.1 * dexTotal + 0.9 * previousSnapshot.DexEma;
     currentSnapshot.VannaEma = 0.1 * vannaTotal + 0.9 * previousSnapshot.VannaEma;
     ```
   - Si `previousSnapshot == null`, inicializar `currentSnapshot.KineticEma = kineticTotal`, etc.

### 3.2 Límites Arquitectónicos e Invariantes
- [x] **Cero dependencias externas**: Sin paquetes NuGet.
- [x] **Sincronización multihilo**: `lock (_dataLock)` intacto en el encolado y consulta de `_optionsSnapshotsQueue`.
- [x] **Preservación de Invariantes Cuantitativas**: Filtro anti-outliers de `KINETIC` (`< 20000000.0`), fallback de Gamma (`0.001`), constante EMA (`0.1 * kineticTotal + 0.9 * ...`), umbral de pico (`emaBaseline * 1.15`), histéresis ATM (`0.75 / 0.65`) y 31 strikes (`ATM ± 15`).

---

## 4. Criterios de Aceptación y Validación (TDD / Verificación)

- [x] CA-01: El validador `.\scripts\validate-spec.ps1` finaliza con código 0 (0 errores, 0 violaciones).
- [x] CA-02: `VelocityHub-vX.dll` se compila y se despliega limpiamente en `C:\AMP Quantower\Settings\Scripts\Indicators\`.
- [x] CA-03: Al arrancar el indicador, las métricas no muestran valores astronómicos ni disparan falsamente el trueno `⚡`.
- [x] CA-04: La EMA y el flujo actual se encuentran en la misma escala temporal (flujo / ventana), permitiendo que `⚡` se active ante picos institucionales reales.
