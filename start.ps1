# Run from any directory: powershell -ExecutionPolicy Bypass -File .\start.ps1
# Keep this terminal open. Ctrl+C stops the web/API; PostgreSQL stays running.
[CmdletBinding()]
param(
    [string]$SecretsDirectory,
    [ValidateSet('Gemini', 'DeepSeek')]
    [string]$AiProvider = 'Gemini',
    [switch]$MockAi,
    [switch]$SkipDatabase,
    [switch]$SkipMigrate
)

$ErrorActionPreference = 'Stop'
$repoRoot = $PSScriptRoot
$launcher = Join-Path $repoRoot 'scripts/start-local-web.ps1'

try {
    foreach ($tool in @('docker', 'dotnet', 'node', 'pnpm', 'powershell.exe')) {
        if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) {
            throw "Missing prerequisite: $tool. Install it and reopen PowerShell."
        }
    }
    if (-not (Test-Path -LiteralPath $launcher)) {
        throw "Missing project launcher: $launcher"
    }
    if (-not $MockAi) {
        if ([string]::IsNullOrWhiteSpace($SecretsDirectory)) {
            $SecretsDirectory = Join-Path $repoRoot 'documents/Test screets'
        }
        if (-not (Test-Path -LiteralPath $SecretsDirectory -PathType Container)) {
            throw 'Credentials directory missing. Use -SecretsDirectory <path> or -MockAi for local offline testing.'
        }
        $SecretsDirectory = (Resolve-Path -LiteralPath $SecretsDirectory).Path
        # Validate documents credentials before starting any service. The API launcher
        # loads them into its private process environment when it starts the server.
        & (Join-Path $repoRoot 'scripts/start-local-api.ps1') -SecretsDirectory $SecretsDirectory -AiProvider $AiProvider -ValidateSecretsOnly
        Write-Host ("Google OAuth and {0} credentials validated; they will be loaded automatically for the API." -f $AiProvider) -ForegroundColor Green
    }

    Push-Location $repoRoot
    try {
        & dotnet --version
        if ($LASTEXITCODE -ne 0) { throw 'The SDK required by global.json is missing. Install that .NET SDK first.' }
        if (-not $SkipDatabase) {
            & docker compose version
            if ($LASTEXITCODE -ne 0) { throw 'Docker Compose is unavailable. Install Docker Desktop with Compose.' }
            # Bound the daemon check so an unresponsive Docker Desktop cannot hang startup.
            $probe = [System.Diagnostics.ProcessStartInfo]::new()
            $probe.FileName = (Get-Command docker -CommandType Application | Select-Object -First 1).Source
            $probe.Arguments = 'info --format "{{.ServerVersion}}"'
            $probe.UseShellExecute = $false
            $probe.CreateNoWindow = $true
            $probe.RedirectStandardOutput = $true
            $probe.RedirectStandardError = $true
            $dockerCheck = [System.Diagnostics.Process]::Start($probe)
            try {
                if (-not $dockerCheck.WaitForExit(15000)) {
                    $dockerCheck.Kill()
                    throw 'Docker Desktop did not respond. Start Docker Desktop, wait until ready, then run start.ps1 again.'
                }
                if ($dockerCheck.ExitCode -ne 0) {
                    throw 'Docker engine is unavailable. Start Docker Desktop, wait until ready, then run start.ps1 again.'
                }
            } finally {
                $dockerCheck.Dispose()
            }
        }
        if (-not $SkipMigrate) {
            & dotnet tool restore --tool-manifest (Join-Path $repoRoot 'dotnet-tools.json')
            if ($LASTEXITCODE -ne 0) { throw 'Could not restore EF Core tools. Check the .NET SDK and NuGet connectivity.' }
        }
        Write-Host 'Starting PostgreSQL, API and web. First startup may take a few minutes.' -ForegroundColor Cyan
        Write-Host 'Web: http://localhost:5173 | API: http://localhost:5000' -ForegroundColor Green
        Write-Host 'Keep this terminal open; press Ctrl+C to stop API/web. PostgreSQL remains running.'
        $options = @{
            AiProvider = $AiProvider
            MockAi = $MockAi
            SkipDatabase = $SkipDatabase
            SkipMigrate = $SkipMigrate
        }
        if (-not [string]::IsNullOrWhiteSpace($SecretsDirectory)) {
            $options.SecretsDirectory = $SecretsDirectory
        }
        & $launcher @options
    } finally {
        Pop-Location
    }
} catch {
    Write-Host ("Startup failed: {0}" -f $_.Exception.Message) -ForegroundColor Red
    exit 1
}
