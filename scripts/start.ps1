<#
.SYNOPSIS
    Arranca CrispASR (Cohere Transcribe 2 Nano) + Coteams.exe (.NET C#) + ventana ligera de UI en Windows.
#>
[CmdletBinding()]
param(
    [switch]$NoBrowser
)

$ErrorActionPreference = "Stop"
$RootDir = Split-Path -Parent $PSScriptRoot
Set-Location $RootDir

# Cargar variables desde .env
if (Test-Path ".env") {
    Get-Content ".env" | ForEach-Object {
        $line = $_.Trim()
        if (-not $line -or $line.StartsWith("#")) { return }
        $idx = $line.IndexOf("=")
        if ($idx -gt 0) {
            $k = $line.Substring(0, $idx).Trim()
            $v = $line.Substring($idx + 1).Trim()
            if (-not [Environment]::GetEnvironmentVariable($k, "Process")) {
                [Environment]::SetEnvironmentVariable($k, $v, "Process")
            }
        }
    }
}

$AppHost = if ($env:APP_HOST) { $env:APP_HOST } else { "127.0.0.1" }
$AppPort = if ($env:APP_PORT) { $env:APP_PORT } else { "8765" }
$SttUrl  = if ($env:STT_URL)  { $env:STT_URL }  else { "http://127.0.0.1:8081" }
$ModelPath = if ($env:CRISPASR_MODEL_PATH) { $env:CRISPASR_MODEL_PATH } else { ".\models\cohere-transcribe-2-nano-q5_k.gguf" }
$Threads = if ($env:CRISPASR_THREADS) { $env:CRISPASR_THREADS } else { "4" }
$TranscriptMode = if ($env:STT_TRANSCRIPT_MODE) { $env:STT_TRANSCRIPT_MODE } else { "clean" }

$SttProc = $null

function Test-UrlOk([string]$Url) {
    try {
        $r = Invoke-WebRequest -Uri $Url -TimeoutSec 2 -UseBasicParsing
        return $r.StatusCode -eq 200
    } catch {
        return $false
    }
}

try {
    # 1) Arrancar CrispASR local si existe y no está ya activo
    $CrispExe = Join-Path $RootDir "bin\crispasr.exe"
    if ((Test-Path $CrispExe) -and (Test-Path $ModelPath)) {
        if (-not (Test-UrlOk "$SttUrl/health")) {
            $Uri = [System.Uri]$SttUrl
            $SttPort = if ($Uri.Port -gt 0) { $Uri.Port } else { 8081 }
            if ($TranscriptMode -eq "clean") {
                $env:CRISPASR_COHERE_V2_CLEAN = "1"
            }
            Write-Host "==> Iniciando CrispASR local en puerto $SttPort ($ModelPath)..." -ForegroundColor Cyan
            $SttProc = Start-Process -FilePath $CrispExe `
                -ArgumentList "--server", "-m", $ModelPath, "--host", "127.0.0.1", "--port", "$SttPort", "-t", "$Threads" `
                -WindowStyle Hidden -PassThru

            for ($i = 0; $i -lt 30; $i++) {
                if (Test-UrlOk "$SttUrl/health") {
                    Write-Host "==> CrispASR listo." -ForegroundColor Green
                    break
                }
                Start-Sleep -Milliseconds 500
            }
        } else {
            Write-Host "==> CrispASR ya activo en $SttUrl."
        }
    } else {
        Write-Warning "bin\crispasr.exe o $ModelPath no encontrados. Ejecuta .\scripts\setup.ps1 primero."
    }

    $UiUrl = "http://${AppHost}:${AppPort}"
    Write-Host "==> Arrancando Coteams (.NET C#) en $UiUrl" -ForegroundColor Cyan

    # 2) Abrir mini ventana (Edge --app con perfil aislado para no mezclarse con Teams PWA)
    if (-not $NoBrowser) {
        Start-Job -ScriptBlock {
            param($TargetUrl)
            $UiProfile = Join-Path $env:LOCALAPPDATA "Coteams\ui-profile"
            New-Item -ItemType Directory -Force -Path $UiProfile | Out-Null
            for ($i = 0; $i -lt 25; $i++) {
                try {
                    $r = Invoke-WebRequest -Uri "$TargetUrl/api/status" -TimeoutSec 2 -UseBasicParsing
                    if ($r.StatusCode -eq 200) {
                        $edge = Get-Command msedge -ErrorAction SilentlyContinue
                        if (-not $edge) {
                            $edgePaths = @(
                                "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe",
                                "${env:ProgramFiles}\Microsoft\Edge\Application\msedge.exe"
                            )
                            $foundEdge = $edgePaths | Where-Object { Test-Path $_ } | Select-Object -First 1
                            if ($foundEdge) {
                                Start-Process $foundEdge -ArgumentList "--user-data-dir=$UiProfile", "--app=$TargetUrl", "--window-size=1120,760"
                                break
                            }
                        } else {
                            Start-Process $edge.Source -ArgumentList "--user-data-dir=$UiProfile", "--app=$TargetUrl", "--window-size=1120,760"
                            break
                        }
                        Start-Process $TargetUrl
                        break
                    }
                } catch {}
                Start-Sleep -Milliseconds 400
            }
        } -ArgumentList $UiUrl | Out-Null
    }

    $env:CRISPASR_AUTO_START = "false"
    $ServeArgs = @("serve", "--host", $AppHost, "--port", "$AppPort")
    if (-not $NoBrowser) {
        $IdleSec = if ($env:COTEAMS_IDLE_SHUTDOWN_SEC) { $env:COTEAMS_IDLE_SHUTDOWN_SEC } else { "5" }
        $ServeArgs += @("--exit-when-idle", "$IdleSec")
    }
    $PublishedExe = Join-Path $RootDir "publish\Coteams.exe"
    if (Test-Path $PublishedExe) {
        & $PublishedExe @ServeArgs
    } else {
        dotnet run --project "src\Coteams\Coteams.csproj" -c Release -- @ServeArgs
    }
} finally {
    if ($SttProc -and -not $SttProc.HasExited) {
        Write-Host "==> Deteniendo CrispASR..."
        Stop-Process -Id $SttProc.Id -Force -ErrorAction SilentlyContinue
    }
}
