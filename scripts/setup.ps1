<#
.SYNOPSIS
    Instala Coteams en Windows (Ryzen 5 PRO / x86_64):
    CrispASR (CPU AVX2 o Vulkan AMD Radeon) + Cohere Transcribe 2 Nano GGUF + Silero VAD + compilación .NET C#.
.EXAMPLE
    .\scripts\setup.ps1
    .\scripts\setup.ps1 -Backend vulkan -Quant q5_k
    .\scripts\setup.ps1 -Model parakeet -Quant q8_0
    .\scripts\setup.ps1 -DryRun
#>
[CmdletBinding()]
param(
    [ValidateSet("cpu", "vulkan", "cpu-legacy")]
    [string]$Backend = "cpu",

    [ValidateSet("cohere", "parakeet")]
    [string]$Model = "cohere",

    [ValidateSet("", "q5_k", "q8_0", "q4_k", "q5_0")]
    [string]$Quant = "",

    [switch]$SkipModel,
    [switch]$DryRun
)

$ErrorActionPreference = "Stop"
$RootDir = Split-Path -Parent $PSScriptRoot
Set-Location $RootDir

$CrispVersion = "v0.8.61"
$AssetName = switch ($Backend) {
    "vulkan"     { "crispasr-windows-x86_64-vulkan.zip" }
    "cpu-legacy" { "crispasr-windows-x86_64-cpu-legacy.zip" }
    default      { "crispasr-windows-x86_64-cpu.zip" }
}
$CrispUrl = "https://github.com/CrispStrobe/CrispASR/releases/download/$CrispVersion/$AssetName"
if ($Model -eq "parakeet") {
    $ResolvedQuant = if ([string]::IsNullOrWhiteSpace($Quant)) { "q8_0" } else { $Quant }
    $ModelFile = "parakeet-tdt-0.6b-v3-$ResolvedQuant.gguf"
    $ModelUrl = "https://huggingface.co/cstr/parakeet-tdt-0.6b-v3-GGUF/resolve/main/$ModelFile"
} else {
    $ResolvedQuant = if ([string]::IsNullOrWhiteSpace($Quant)) { "q5_k" } else { $Quant }
    $ModelFile = "cohere-transcribe-2-nano-$ResolvedQuant.gguf"
    $ModelUrl = "https://huggingface.co/cstr/cohere-transcribe-2.0-nano-GGUF/resolve/main/$ModelFile"
}
$SileroUrl = "https://github.com/snakers4/silero-vad/raw/master/src/silero_vad/data/silero_vad.onnx"

$DotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue

Write-Host "==> Coteams setup (Windows · .NET C#)" -ForegroundColor Cyan
Write-Host "    CrispASR asset : $AssetName"
Write-Host "    Modelo STT     : $ModelFile"
Write-Host "    .NET SDK       : $(if ($DotnetCmd) { $DotnetCmd.Source } else { 'no encontrado (requiere .NET 10 SDK)' })"

if ($DryRun) {
    Write-Host "[dry-run] CrispASR URL : $CrispUrl"
    Write-Host "[dry-run] Model URL    : $ModelUrl"
    Write-Host "[dry-run] Silero URL   : $SileroUrl"
    Write-Host "[dry-run] Build cmd    : dotnet publish src\Coteams\Coteams.csproj -c Release -o publish"
    exit 0
}

if (-not $DotnetCmd) {
    Write-Error "No se encontró el SDK de .NET ('dotnet'). Instala .NET 10 SDK desde https://dotnet.microsoft.com/download o con: winget install Microsoft.DotNet.SDK.10"
    exit 1
}

New-Item -ItemType Directory -Force -Path "bin", "models", "data", "exports" | Out-Null

# 1) Descargar CrispASR para Windows
$CrispExe = Join-Path $RootDir "bin\crispasr.exe"
if (-not (Test-Path $CrispExe)) {
    Write-Host "==> Descargando CrispASR ($AssetName)..." -ForegroundColor Cyan
    $TmpZip = Join-Path $env:TEMP "crispasr-$CrispVersion.zip"
    $TmpDir = Join-Path $env:TEMP "crispasr-extract-$([guid]::NewGuid().ToString('N'))"
    Invoke-WebRequest -Uri $CrispUrl -OutFile $TmpZip -UseBasicParsing
    Expand-Archive -Path $TmpZip -DestinationPath $TmpDir -Force
    Get-ChildItem -Path $TmpDir -Recurse -File | Where-Object {
        $_.Name -eq "crispasr.exe" -or $_.Extension -eq ".dll"
    } | ForEach-Object {
        Copy-Item -Path $_.FullName -Destination (Join-Path $RootDir "bin") -Force
    }
    Remove-Item -Force -Recurse $TmpZip, $TmpDir -ErrorAction SilentlyContinue
} else {
    Write-Host "==> bin\crispasr.exe ya existe."
}

# 2) Descargar Cohere Transcribe 2 Nano GGUF + Silero VAD ONNX
if (-not $SkipModel) {
    $ModelPath = Join-Path $RootDir "models\$ModelFile"
    if (-not (Test-Path $ModelPath)) {
        Write-Host "==> Descargando $ModelFile..." -ForegroundColor Cyan
        $PartPath = "$ModelPath.part"
        Invoke-WebRequest -Uri $ModelUrl -OutFile $PartPath -UseBasicParsing
        Move-Item -Path $PartPath -Destination $ModelPath -Force
    } else {
        Write-Host "==> models\$ModelFile ya existe."
    }

    $SileroPath = Join-Path $RootDir "models\silero_vad.onnx"
    if (-not (Test-Path $SileroPath)) {
        Write-Host "==> Descargando silero_vad.onnx (opcional)..." -ForegroundColor Cyan
        try {
            Invoke-WebRequest -Uri $SileroUrl -OutFile $SileroPath -UseBasicParsing
        } catch {
            Write-Warning "No se pudo descargar silero_vad.onnx; se usará el VAD energético integrado."
        }
    }
}

# 3) Compilar y publicar Coteams.exe (.NET C#)
Write-Host "==> Compilando Coteams.exe (.NET C#)..." -ForegroundColor Cyan
& $DotnetCmd.Source publish "src\Coteams\Coteams.csproj" -c Release -o "publish"
if ($LASTEXITCODE -ne 0) {
    Write-Error "Error compilando Coteams.csproj."
    exit $LASTEXITCODE
}

# 4) Crear .env inicial si no existe
if (-not (Test-Path ".env")) {
    Copy-Item ".env.example" ".env"
    $EnvContent = Get-Content ".env" -Raw
    $EnvContent = $EnvContent -replace "(?m)^CRISPASR_MODEL_PATH=.*$", "CRISPASR_MODEL_PATH=./models/$ModelFile"
    $EnvContent = $EnvContent -replace "(?m)^STT_MODEL=.*$", "STT_MODEL=$ModelFile"
    Set-Content -Path ".env" -Value $EnvContent -Encoding UTF8
    Write-Host "==> Creado .env. Edita LLM_BASE_URL, LLM_API_KEY y LLM_MODEL con tu clave de OpenCode/Mistral." -ForegroundColor Yellow
}

Write-Host "==> Listo. Arranca con: .\scripts\start.ps1" -ForegroundColor Green
