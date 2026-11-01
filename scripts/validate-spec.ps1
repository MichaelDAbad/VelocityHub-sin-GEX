<#
.SYNOPSIS
    Validador Automatizado SDD (Spec-Driven Development) para VelocityHub-vX.
.DESCRIPTION
    Ejecuta el Paso 4 del ciclo SDD:
    1. Verifica la existencia de los artefactos de gobernanza SDD (AGENTS.md, SYSTEM_SPEC.md, TEMPLATE_SPEC.md).
    2. Audita estaticamente los Limites Arquitectonicos e Invariantes del codigo C# (Guardrails).
    3. Compila el proyecto en modo Debug/Release con dotnet build.
    4. Verifica el artefacto generado y las reglas de despliegue en Quantower (Speed Kit).
#>

param(
    [string]$Configuration = "Debug"
)

$ErrorActionPreference = "Stop"
$ProjectRoot = Split-Path -Parent $PSScriptRoot
Set-Location $ProjectRoot

Write-Host "============================================================" -ForegroundColor Cyan
Write-Host "   SDD AUTOMATED VALIDATOR - VelocityHub-vX                 " -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan

$failures = 0

function Assert-Condition {
    param(
        [bool]$Condition,
        [string]$SuccessMessage,
        [string]$FailureMessage
    )
    if ($Condition) {
        Write-Host "  [PASS] $SuccessMessage" -ForegroundColor Green
    }
    else {
        Write-Host "  [FAIL] $FailureMessage" -ForegroundColor Red
        $script:failures++
    }
}

# -------------------------------------------------------------------------
# 1. Verificacion de Documentacion Viva SDD
# -------------------------------------------------------------------------
Write-Host "`n[1/4] Verificando Contrato Digital y Especificaciones..." -ForegroundColor Yellow

Assert-Condition (Test-Path "$ProjectRoot\AGENTS.md") `
    "Contrato para agentes (AGENTS.md) presente." `
    "Falta AGENTS.md en la raiz del repositorio."

Assert-Condition (Test-Path "$ProjectRoot\specs\SYSTEM_SPEC.md") `
    "Plano Maestro del Sistema (specs/SYSTEM_SPEC.md) presente." `
    "Falta specs/SYSTEM_SPEC.md."

Assert-Condition (Test-Path "$ProjectRoot\specs\TEMPLATE_SPEC.md") `
    "Plantilla de especificaciones (specs/TEMPLATE_SPEC.md) presente." `
    "Falta specs/TEMPLATE_SPEC.md."

# -------------------------------------------------------------------------
# 2. Auditoria Estatica de Limites Arquitectonicos (Guardrails)
# -------------------------------------------------------------------------
Write-Host "`n[2/4] Auditando Limites Arquitectonicos e Invariantes en Codigo..." -ForegroundColor Yellow

$csprojContent = Get-Content "$ProjectRoot\VelocityHubIndicator.csproj" -Raw
$indicatorContent = Get-Content "$ProjectRoot\VelocityHubIndicator.cs" -Raw
$floatingFormContent = Get-Content "$ProjectRoot\FloatingHudForm.cs" -Raw
$rtdClientContent = Get-Content "$ProjectRoot\TosRtdClient.cs" -Raw
$rtdEventContent = Get-Content "$ProjectRoot\IRTDUpdateEvent.cs" -Raw
$rtdSinkContent = Get-Content "$ProjectRoot\RtdUpdateSink.cs" -Raw
$symbolBuilderContent = Get-Content "$ProjectRoot\OptionSymbolBuilder.cs" -Raw

# Guardrail 1: Cero paquetes NuGet externos y referencias Private=false
$hasPackageRef = [bool]($csprojContent -match "<PackageReference")
Assert-Condition (-not $hasPackageRef) `
    "Guardrail NuGet: Cero dependencias NuGet externas en VelocityHubIndicator.csproj." `
    "Violacion de Guardrail: Se detecto <PackageReference> en VelocityHubIndicator.csproj."

# Guardrail 2: Sincronizacion multihilo de colas de tiempo real (lock (_dataLock))
$lockMatches = ([regex]::Matches($indicatorContent, "lock\s*\(_dataLock\)")).Count
Assert-Condition ($lockMatches -ge 4) `
    "Invariante Concurrencia: Sincronizacion lock (_dataLock) activa en colas de ticks y muestras ($lockMatches bloques)." `
    "Violacion de Concurrencia: Faltan bloques lock (_dataLock) en VelocityHubIndicator.cs (esperados >= 4, encontrados $lockMatches)."

# Guardrail 3: Aislamiento STA y seguridad Cross-Thread del HUD Flotante
$hasFloatingStaAndSafety = [bool](
    ($indicatorContent -match "_floatingHudThread\.SetApartmentState\(ApartmentState\.STA\)") -and
    ($indicatorContent -match "lock\s*\(s_FloatingHudGlobalLock\)") -and
    ($floatingFormContent -match "InvokeRequired") -and
    ($floatingFormContent -match "BeginInvoke") -and
    ($floatingFormContent -match "Color\.FromArgb\(255,\s*bg\.R,\s*bg\.G,\s*bg\.B\)")
)
Assert-Condition $hasFloatingStaAndSafety `
    "Invariante HUD Flotante: Hilo STA, s_FloatingHudGlobalLock, InvokeRequired/BeginInvoke y BackColor Alpha=255 verificados." `
    "Violacion en HUD Flotante: Se altero el aislamiento STA, BeginInvoke o el BackColor solido en FloatingHudForm.cs / VelocityHubIndicator.cs."

# Guardrail 4: Limpieza de recursos GDI+ y ciclo de vida en OnClear
$hasGdiAndClearLifecycle = [bool](
    ($indicatorContent -match "using\s*\(GraphicsPath\s+path\s*=") -and
    ($indicatorContent -match "font\.Dispose\(\)") -and
    ($indicatorContent -match "StopFloatingHud\(\)") -and
    ($indicatorContent -match "FloatingHudForm\.CloseAllFormsForIndicator\(this\)") -and
    ($indicatorContent -match "_optionsPollTimer\.Dispose\(\)") -and
    ($indicatorContent -match "_rtdClient\?\.Dispose\(\)")
)
Assert-Condition $hasGdiAndClearLifecycle `
    "Invariante GDI+ y Ciclo de Vida: Bloques using/Dispose y limpieza completa en OnClear() verificados." `
    "Violacion de Ciclo de Vida o GDI+: Falta liberacion de recursos GDI+, Timer, FloatingHudForm o TosRtdClient en VelocityHubIndicator.cs."

# Guardrail 5: Histeresis ATM (0.75 / 0.65) y ventana de 31 strikes (-15..15)
$hasAtmHysteresis = [bool](
    ($indicatorContent -match "StrikeInterval\s*\*\s*0\.75") -and
    ($indicatorContent -match "StrikeInterval\s*\*\s*0\.65") -and
    ($indicatorContent -match "int\s+i\s*=\s*-15;\s*i\s*<=\s*15;\s*i\+\+")
)
Assert-Condition $hasAtmHysteresis `
    "Invariante Cadena 0DTE: Histeresis ATM (0.75 / 0.65) y ventana de 31 strikes (-15..15) verificadas." `
    "Violacion en Cadena 0DTE: Se altero la histeresis ATM o el rango de strikes (-15..15) en VelocityHubIndicator.cs."

# Guardrail 6: Invariante de formulas cuantitativas (KINETIC, GEX, DEX, VANNA, EMA 0.1/0.9 y Spike 1.15x)
$hasQuantitativeFormulas = [bool](
    ($indicatorContent -match "20000000\.0") -and
    ($indicatorContent -match "0\.1\s*\*\s*kineticTotal\s*\+\s*0\.9\s*\*") -and
    ($indicatorContent -match "emaBaseline\s*\*\s*1\.15") -and
    ($indicatorContent -match "ThreadPool\.QueueUserWorkItem")
)
Assert-Condition $hasQuantitativeFormulas `
    "Invariante Cuantitativa y Alertas: Filtro KINETIC (<20M), EMA (0.1/0.9), umbral Spike (1.15x) y audio en ThreadPool verificados." `
    "Violacion Cuantitativa: Se alteraron las constantes de KINETIC, EMA, Spike 1.15x o el despacho asincrono de audio."

# Guardrail 7: Motor COM STA compartido en AppDomain e interfaz IRTDUpdateEvent
$hasSharedComEngine = [bool](
    ($rtdClientContent -match "TOS_RTD_ENGINE_DICT") -and
    ($rtdClientContent -match "ApartmentState\.STA") -and
    ($rtdClientContent -match "Marshal\.ReleaseComObject") -and
    ($rtdEventContent -match "A43788C1-D91B-11D3-8F39-00C04F3651B8")
)
Assert-Condition $hasSharedComEngine `
    "Invariante COM RTD: Motor compartido TOS_RTD_ENGINE_DICT en hilo STA, ReleaseComObject y GUID IRTDUpdateEvent verificados." `
    "Violacion de Invariante COM RTD: Se altero el motor compartido STA en TosRtdClient.cs o el GUID en IRTDUpdateEvent.cs."

# Guardrail 8: Codigo 100% libre de identificadores ofuscados (SPEC-002, SPEC-003 y SPEC-004)
$hasCleanCodebase = [bool](
    ($rtdSinkContent -match "_heartbeatInterval") -and
    ($symbolBuilderContent -match "MonthCodes") -and
    ($symbolBuilderContent -match "IsLastBusinessDayOfMonth") -and
    ($rtdClientContent -match "ComThreadLoop") -and
    ($indicatorContent -match "OptionsMetricSnapshot") -and
    ($indicatorContent -match "OnOptionsPollTimerElapsed") -and
    ($indicatorContent -match "RenderHud") -and
    (-not ($indicatorContent -match "NestedType_|\bf_[A-Za-z]_|\bm_[A-Za-z]_")) -and
    (-not ($rtdClientContent -match "NestedType_|\bf_[A-Za-z]_|\bm_[A-Za-z]_")) -and
    (-not ($floatingFormContent -match "m_A_161"))
)
Assert-Condition $hasCleanCodebase `
    "Guardrail Nomenclatura (SPEC-002/003/004): 100% de los modulos C# libres de nombres ofuscados." `
    "Violacion de Nomenclatura: Se detectaron identificadores ofuscados residuales (NestedType_, f_A_, m_A_)."

# -------------------------------------------------------------------------
# 3. Compilacion Automatizada (.NET Build)
# -------------------------------------------------------------------------
Write-Host "`n[3/4] Ejecutando Compilacion (.NET Build -c $Configuration)..." -ForegroundColor Yellow

$buildOutput = dotnet build "$ProjectRoot\VelocityHubIndicator.csproj" -c $Configuration --nologo 2>&1
$buildExitCode = $LASTEXITCODE

if ($buildExitCode -eq 0) {
    Write-Host "  [PASS] Compilacion exitosa sin errores." -ForegroundColor Green
}
else {
    Write-Host "  [FAIL] La compilacion fallo con codigo $buildExitCode" -ForegroundColor Red
    $buildOutput | ForEach-Object { Write-Host "         $_" -ForegroundColor Gray }
    $failures++
}

# -------------------------------------------------------------------------
# 4. Verificacion de Despliegue Speed Kit
# -------------------------------------------------------------------------
Write-Host "`n[4/4] Verificando Artefacto Compilado y Despliegue..." -ForegroundColor Yellow

$localDll = "$ProjectRoot\bin\$Configuration\net8.0-windows7.0\VelocityHub-vX.dll"
Assert-Condition (Test-Path $localDll) `
    "Binario local generado: $localDll" `
    "No se encontro el binario compilado en $localDll"

$quantowerDeployDir = "C:\AMP Quantower\Settings\Scripts\Indicators"
$quantowerDeployDll = "$quantowerDeployDir\VelocityHub-vX.dll"
$quantowerDeployPdb = "$quantowerDeployDir\VelocityHub-vX.pdb"
$quantowerDeployDeps = "$quantowerDeployDir\VelocityHub-vX.deps.json"
$onlyTargetDllCopied = [bool]($csprojContent -match 'SourceFiles="\$\(TargetPath\)"')

Assert-Condition $onlyTargetDllCopied `
    'Regla Deploy: VelocityHubIndicator.csproj copia unicamente $(TargetPath) (solo la DLL).' `
    'Violacion de Deploy: CopyToQuantower debe copiar exclusivamente $(TargetPath).'

if (Test-Path $quantowerDeployDir) {
    Assert-Condition (Test-Path $quantowerDeployDll) `
        "Binario desplegado en Quantower: $quantowerDeployDll" `
        "Fallo el despliegue hacia $quantowerDeployDll"

    $noExtraArtifacts = (-not (Test-Path $quantowerDeployPdb)) -and (-not (Test-Path $quantowerDeployDeps))
    Assert-Condition $noExtraArtifacts `
        "Limpieza Deploy: Solo existe VelocityHub-vX.dll (sin .pdb ni .deps.json en Quantower)." `
        "Se encontraron archivos residuales (.pdb o .deps.json) en la carpeta de Quantower."
}
else {
    Write-Host "  [INFO] Directorio de despliegue Quantower no presente en esta maquina (omitido)." -ForegroundColor DarkGray
}

Write-Host "`n============================================================" -ForegroundColor Cyan
if ($failures -eq 0) {
    Write-Host "   RESULTADO SDD: VALIDACION APROBADA (0 errores)           " -ForegroundColor Green
    Write-Host "============================================================" -ForegroundColor Cyan
    exit 0
}
else {
    Write-Host "   RESULTADO SDD: VALIDACION RECHAZADA ($failures fallos)    " -ForegroundColor Red
    Write-Host "============================================================" -ForegroundColor Cyan
    exit 1
}
