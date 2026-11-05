# SPEC-016: Modernización y Resiliencia del Motor de Alertas (Audio Fallback, Desacoplamiento y Feedback Visual)

- **Estado**: `VERIFICADA`
- **Fecha**: 2026-11-05
- **Autor / Arquitecto**: Antigravity SDD Engine
- **Archivos Afectados**:
  - `VelocityHubIndicator.cs`
  - `specs/SYSTEM_SPEC.md`
  - `specs/016-modernize-alert-engine.spec.md`

---

## 1. Intención de Negocio (Agile / Propósito)

### Problema o Necesidad
La auditoría del sistema de alertas en `VelocityHub-vX` reveló 5 deficiencias críticas que provocaban que las alertas no funcionaran en la práctica para los operadores:
1. **Silencio absoluto por falta de sonido fallback**: Si el usuario no seleccionaba manualmente un archivo `.wav` en su disco (`HudVelocityAlertCustomSound1 = ""`), la función `PlayAlertSoundAsync` abortaba en silencio.
2. **Acoplamiento rígido al ciclo GDI+ (`RenderHud`)**: Las condiciones de alerta solo se evaluaban dentro de `RenderHud`. Si el gráfico no se repintaba (pestaña oculta, minimizada o sin nuevos eventos de interfaz), las alertas no se evaluaban.
3. **Efecto ametralladora (Level-triggered vs Edge-triggered)**: En ventanas deslizantes de 10s, un volumen alto provocaba que la alerta sonara repetitivamente cada 1 segundo mientras duraban los ticks en la cola.
4. **Falta de feedback visual en el HUD**: El operador no tenía confirmación visual de cuándo o qué alerta se activaba.
5. **Cero trazabilidad**: No se emitía ningún registro en el panel de logs de Quantower.

### Historia de Usuario
> **Como** trader institucional y cuantitativo que opera volatilidad intradía con `VelocityHub-vX`,  
> **quiero** que el motor de alertas reproduzca sonido nativo/fallback de inmediato al activarse (incluso sin un archivo `.wav` personalizado configurado), evalúe los umbrales de cinta y opciones de manera desacoplada y continua, evite ráfagas repetitivas mediante control de flanco/cooldown y proporcione feedback visual en el HUD,  
> **para** reaccionar instantáneamente a picos de volumen y confluencia direccional sin falsas alarmas, saturación sonora ni depender de que el gráfico esté visible en pantalla.

---

## 2. Comportamiento Esperado (BDD - Escenarios de Negocio)

### Escenario 1: Alerta de Velocidad V1 con Fallback Automático y Feedback Visual
- **Dado (Given)** que el indicador tiene activa `EnableHudVelocityAlert1 = true`, umbral `HudVelocityAlertThreshold1 = 5000` y `HudVelocityAlertCustomSound1 = ""` (sin archivo personalizado),
- **Cuando (When)** el volumen en la ventana V1 cruza o supera los 5.000 contratos,
- **Entonces (Then)**:
  1. `PlayAlertSoundAsync` detecta la ausencia de archivo WAV personalizado y reproduce de inmediato el sonido nativo de Quantower (`Sounds\DefaultAlert.wav`) o `System.Media.SystemSounds.Asterisk` como fallback en el `ThreadPool`.
  2. El HUD resalta visualmente la celda V1 con un destello/borde iluminado y distintivo durante 2 segundos.
  3. Se registra una entrada limpia en el log de Quantower (`[VelocityHub] 🔔 Alerta V1 disparada: Volumen X >= 5000`).
  4. El sistema activa el cooldown configurado (por defecto 5 segundos) impidiendo el spam sonoro continuo.

### Escenario 2: Alerta de Confluencia Direccional Desacoplada
- **Dado (Given)** que `EnableConfluenceAlert = true`, con `ConfluenceThreshold = 65%` y `ConfluenceMinDelta = 500`,
- **Cuando (When)** las 4 métricas de opciones (`KINETIC`, `GEX`, `DEX`, `VANNA`) superan simultáneamente el 65% de ratio alcista y el Delta acumulado supera +500 (con volumen V1 requerido),
- **Entonces (Then)** se dispara la alerta de confluencia alcista de forma asíncrona en el `ThreadPool`, el centro del footer del HUD muestra centrado `⚡ CONFLUENCIA ALCISTA ⚡` sin ocultar el estado de conexión de TOS en la esquina derecha y se registra el evento en los logs, incluso si la ventana del gráfico está en segundo plano.

### Escenario 3: Prevención de Repetición Molesta (Control de Flanco y Cooldown)
- **Dado (Given)** que una alerta de volumen se acaba de disparar a las `10:00:00.000` y los ticks continúan en la ventana deslizante a las `10:00:01.000`,
- **Cuando (When)** transcurre 1 segundo adicional con el volumen aún por encima del umbral,
- **Entonces (Then)** la alerta NO se re-dispara de inmediato, respetando el `AlertCooldownSeconds` configurado (por defecto 5s) y requiriendo un nuevo cruce o expiración del cooldown antes de un nuevo disparo.

---

## 3. Plano Técnico (SDD - Contrato para la IA)

### 3.1 Componentes y Estructuras de Datos
- **Nuevos Parámetros de Entrada (`[InputParameter]`)**:
  - `AlertCooldownSeconds` (SortIndex `95`, rango `1..300`, defecto `5`): Segundos de enfriamiento entre disparos sucesivos de la misma alerta.
  - `EnableHudAlertFlash` (SortIndex `96`, bool, defecto `true`): Habilita o deshabilita el destello visual en las celdas del HUD.
- **Campos de Estado de Alertas**:
  - `_lastVel1AlertUtc` (`DateTime`): Marca temporal UTC del último disparo V1.
  - `_lastVel2AlertUtc` (`DateTime`): Marca temporal UTC del último disparo V2.
  - `_lastConfluenceAlertUtc` (`DateTime`): Marca temporal UTC del último disparo de Confluencia.
  - `_vel1AlertArmed` (`bool`): Bandera para detección de flanco ascendente V1.
  - `_vel2AlertArmed` (`bool`): Bandera para detección de flanco ascendente V2.
  - `_confluenceAlertArmed` (`bool`): Bandera para detección de flanco de confluencia.
- **Métodos Nuevos / Modificados**:
  - `ResolveDefaultAlertSoundPath()`: Resuelve la ruta al archivo `DefaultAlert.wav` de Quantower o retorna `null` para fallback a `SystemSounds.Asterisk`.
  - `PlayAlertSoundAsync(string customSoundPath, string alertName)`: Reproducción asíncrona segura en `ThreadPool.QueueUserWorkItem` con fallback garantizado y logging en Quantower.
  - `EvaluateAlertsUnderLock(...)`: Método centralizado que evalúa condiciones de volumen y confluencia tanto desde el timer de opciones (`500ms`) como desde `OnSymbolNewLast` (muestreo desacoplado de la UI).
  - `RenderHud(...)`: Lee el estado de destello visual (`(utcNow - _lastAlertUtc).TotalSeconds < 2.0`) y renderiza un resalte nítido en la celda correspondiente.

### 3.2 Límites Arquitectónicos e Invariantes
- [x] **Cero dependencias externas**: No se añaden paquetes NuGet (`<PackageReference>`) en `VelocityHubIndicator.csproj`.
- [x] **Sincronización de colas en tiempo real**: Toda lectura en `_tapeTicksQueue` y `_optionsSnapshotsQueue` se realiza dentro de `lock (_dataLock)`.
- [x] **Invariante Cuantitativa y Alertas**: Mantiene filtro `20000000.0`, EMA `0.1/0.9`, Spike `1.15x` y despacho asíncrono con `ThreadPool.QueueUserWorkItem`.
- [x] **Seguridad GDI+**: Todo pincel, pluma o fuente para el destello visual se libera con `using` / `Dispose()`.

---

## 4. Criterios de Aceptación (TDD / Verificación)

- [x] **CA-01**: `PlayAlertSoundAsync` emite sonido audible vía `SoundPlayer` o `SystemSounds.Asterisk` incluso cuando el archivo `.wav` personalizado está vacío `""`.
- [x] **CA-02**: Las alertas de velocidad y confluencia se evalúan de forma desacoplada y continua en segundo plano bajo `lock (_dataLock)`.
- [x] **CA-03**: El destello visual en el HUD se dibuja durante 2 segundos tras dispararse una alerta cuando `EnableHudAlertFlash == true`.
- [x] **CA-04**: El script `.\scripts\validate-spec.ps1` finaliza con `0 errores` y todos los guardrails aprobados.
- [x] **CA-05**: El binario compilado se despliega correctamente en `C:\AMP Quantower\Settings\Scripts\Indicators\VelocityHub-vX.dll`.
