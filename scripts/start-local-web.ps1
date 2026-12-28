# Start the full local Logonexus web stack (PostgreSQL, API, and SvelteKit frontend).
[CmdletBinding()]
param(
    [string]$SecretsDirectory,
    [ValidateSet('Gemini', 'DeepSeek')]
    [string]$AiProvider = 'Gemini',
    [switch]$SkipDatabase,
    [switch]$SkipMigrate,
    [switch]$MockAi
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($SecretsDirectory)) {
    $SecretsDirectory = Join-Path $PSScriptRoot '../documents/Test screets'
}
$repoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$frontendDir = (Resolve-Path -LiteralPath (Join-Path $repoRoot 'src/frontend')).Path
$apiScript = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'start-local-api.ps1')).Path

if (-not $SkipDatabase) {
    Write-Host 'Starting PostgreSQL (logonexus-postgres)...' -ForegroundColor Cyan
    & docker compose -f (Join-Path $repoRoot 'docker-compose.yml') up -d postgres --wait
    if ($LASTEXITCODE -ne 0) {
        throw 'Failed to start PostgreSQL via Docker Compose.'
    }
}

if (-not $SkipMigrate) {
    Write-Host 'Applying EF Core database migrations...' -ForegroundColor Cyan
    Push-Location $repoRoot
    try {
        & dotnet ef database update -p src/Logonexus.Api -s src/Logonexus.Api
        if ($LASTEXITCODE -ne 0) {
            throw 'Database migration failed.'
        }
    } finally {
        Pop-Location
    }
}

Write-Host 'Starting Logonexus API on http://localhost:5000...' -ForegroundColor Cyan
if ($MockAi) {
    $apiProcess = Start-Process -FilePath 'dotnet' `
        -ArgumentList @('run', '--project', ('"{0}"' -f (Join-Path $repoRoot 'src/Logonexus.Api'))) `
        -WorkingDirectory $repoRoot `
        -PassThru `
        -NoNewWindow
} else {
    $pwshExe = (Get-Command powershell.exe -CommandType Application | Select-Object -First 1).Source
    $apiProcess = Start-Process -FilePath $pwshExe `
        -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', ('"{0}"' -f $apiScript), '-SecretsDirectory', ('"{0}"' -f $SecretsDirectory), '-AiProvider', $AiProvider) `
        -WorkingDirectory $repoRoot `
        -PassThru `
        -NoNewWindow
}

try {
    # Wait for the API to start listening on port 5000 before starting Vite.
    $deadline = (Get-Date).AddSeconds(60)
    $apiReady = $false
    while ((Get-Date) -lt $deadline) {
        if ($apiProcess.HasExited) {
            throw "API process exited early with code $($apiProcess.ExitCode)."
        }
        $client = [System.Net.Sockets.TcpClient]::new()
        try {
            $connect = $client.BeginConnect('127.0.0.1', 5000, $null, $null)
            if ($connect.AsyncWaitHandle.WaitOne(250, $false)) {
                $client.EndConnect($connect)
                $apiReady = $true
                break
            }
        } catch {
            # Port not open yet.
        } finally {
            $client.Dispose()
        }
        Start-Sleep -Milliseconds 300
    }

    if (-not $apiReady) {
        throw 'Timed out waiting for Logonexus API on http://localhost:5000.'
    }

    Push-Location $frontendDir
    try {
        if (-not (Test-Path -LiteralPath (Join-Path $frontendDir 'node_modules'))) {
            Write-Host 'Installing frontend dependencies...' -ForegroundColor Cyan
            & pnpm install
            if ($LASTEXITCODE -ne 0) {
                throw 'pnpm install failed.'
            }
        }

        Write-Host 'Starting SvelteKit frontend on http://localhost:5173...' -ForegroundColor Green
        & pnpm dev
        if ($LASTEXITCODE -ne 0) {
            throw "Frontend dev server exited with code $LASTEXITCODE."
        }
    } finally {
        Pop-Location
    }
} finally {
    if ($apiProcess -and -not $apiProcess.HasExited) {
        Write-Host 'Stopping Logonexus API...' -ForegroundColor Yellow
        & taskkill /PID $apiProcess.Id /T /F | Out-Null
    }
}
