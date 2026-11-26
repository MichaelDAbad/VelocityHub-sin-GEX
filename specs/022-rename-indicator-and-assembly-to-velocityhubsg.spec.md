# SPEC-022: Renombrar ensamblado e indicador a VelocityHubSG

- **Estado**: `IMPLEMENTADA`
- **Fecha**: 2026-11-25
- **Autor / Arquitecto**: Antigravity
- **Archivos Afectados**: `VelocityHubIndicator.csproj`, `VelocityHubIndicator.cs`, `FloatingHudForm.cs`, `scripts/validate-spec.ps1`, `specs/SYSTEM_SPEC.md`

---

## 1. Intención de Negocio (Agile / Propósito)

### Problema o Necesidad
El proyecto `VelocityHub-sin-GEX` compilaba bajo el nombre de ensamblado `VelocityHub-vX.dll` y asignaba el nombre de indicador `"Velocity HUB"`. 
Esto causaba colisión directa de archivos con el proyecto principal `VelocityHub-vX`, sobrescribiendo la DLL en `C:\AMP Quantower\Settings\Scripts\Indicators\` e impidiendo que el usuario pueda tener e identificar ambas variantes en Quantower al mismo tiempo.

### Historia de Usuario
> **Como** trader y usuario de Quantower,  
> **quiero** que la variante sin GEX compile con el nombre `VelocityHubSG.dll` y exponga el nombre de indicador `VelocityHubSG`,  
> **para** poder cargar y diferenciar ambas versiones simultáneamente en la plataforma sin conflictos de archivos ni de catálogo.

---

## 2. Comportamiento Esperado (BDD - Escenarios de Negocio)

### Escenario 1: Compilación y despliegue independiente
- **Dado (Given)** el proyecto `VelocityHub-sin-GEX`,
- **Cuando (When)** se ejecuta la compilación (`dotnet build`),
- **Entonces (Then)** genera el binario `VelocityHubSG.dll` y lo despliega a `C:\AMP Quantower\Settings\Scripts\Indicators\VelocityHubSG.dll`.
- **Y (And)** no sobrescribe ni colisiona con `VelocityHub-vX.dll`.

### Escenario 2: Identificación del indicador en Quantower
- **Dado (Given)** Quantower ejecutando y listando los scripts disponibles,
- **Cuando (When)** el usuario abre la lista de indicadores o agrega el indicador al gráfico,
- **Entonces (Then)** el indicador se identifica unívocamente con el nombre `VelocityHubSG` (`ShortName` y `Name`).
- **Y (And)** la ventana del HUD flotante lleva el título `VelocityHubSG - Floating HUD`.

---

## 3. Plano Técnico (SDD - Contrato para la IA)

### 3.1 Modificaciones en `VelocityHubIndicator.csproj`
- `<AssemblyName>VelocityHubSG</AssemblyName>`
- `<AssemblyTitle>VelocityHubSG</AssemblyTitle>`
- `<Product>VelocityHubSG</Product>`

### 3.2 Modificaciones en Código C#
- `VelocityHubIndicator.cs`:
  - `public override string ShortName => "VelocityHubSG";`
  - Constructor: `Name = "VelocityHubSG";`
- `FloatingHudForm.cs`:
  - `Text = "VelocityHubSG - Floating HUD";`

### 3.3 Modificaciones en Scripts y Gobernanza
- `scripts/validate-spec.ps1`:
  - Se actualiza la verificación de salida local y de despliegue a `VelocityHubSG.dll`.
- `specs/SYSTEM_SPEC.md`:
  - Actualización de `AssemblyName` y artefacto de salida a `VelocityHubSG.dll`.

---

## 4. Criterios de Aceptación y Validación (TDD / Verificación)

- [ ] CA-01: `VelocityHubIndicator.csproj` contiene `<AssemblyName>VelocityHubSG</AssemblyName>`.
- [ ] CA-02: `VelocityHubIndicator.cs` define `ShortName => "VelocityHubSG"` y `Name = "VelocityHubSG"`.
- [ ] CA-03: `.\scripts\validate-spec.ps1` finaliza con código de salida 0 (0 errores de validación y compilación exitosa).
- [ ] CA-04: El archivo `C:\AMP Quantower\Settings\Scripts\Indicators\VelocityHubSG.dll` es generado y desplegado correctamente.
