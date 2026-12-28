# Run the local API with operator credentials. Keep values out of the
# command line, build environment, frontend and published configuration.
[CmdletBinding()]
param(
    [string]$SecretsDirectory,
    [ValidateSet('Gemini', 'DeepSeek')]
    [string]$AiProvider = 'Gemini',
    [switch]$ValidateSecretsOnly
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($SecretsDirectory)) {
    $SecretsDirectory = Join-Path $PSScriptRoot '../documents/Test screets'
}
$api = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../src/Logonexus.Api')).Path
$googleFiles = @(Get-ChildItem -LiteralPath $SecretsDirectory -File -Filter 'client_secret*.json')
if ($googleFiles.Count -ne 1) {
    throw 'Expected exactly one Google OAuth web client JSON file in the secret directory.'
}
$keyFile = $null
if ($AiProvider -eq 'DeepSeek') {
    # An existing process variable can supply the key directly or as a file.
    $keyFile = $env:AiCredentials__DeepSeekApiKeyFile
    if ([string]::IsNullOrWhiteSpace($keyFile) -and [string]::IsNullOrWhiteSpace($env:AiCredentials__DeepSeekApiKey)) {
        $keyFile = Join-Path $SecretsDirectory 'deepseek api key.txt'
    }
} else {
    $keyFile = Join-Path $SecretsDirectory 'gemini api key.txt'
}
if (-not [string]::IsNullOrWhiteSpace($keyFile)) {
    $keyFile = (Resolve-Path -LiteralPath $keyFile).Path
    if ([string]::IsNullOrWhiteSpace([IO.File]::ReadAllText($keyFile))) {
        throw "The $AiProvider API key file is empty."
    }
}
try {
    $google = (Get-Content -LiteralPath $googleFiles[0].FullName -Raw -Encoding UTF8 | ConvertFrom-Json).web
} catch {
    throw 'Could not read the Google OAuth web client JSON.'
}
$origin = 'http://localhost:5173'
if ([string]::IsNullOrWhiteSpace($google.client_id) -or
    [string]::IsNullOrWhiteSpace($google.client_secret) -or
    $google.redirect_uris -cnotcontains "$origin/api/auth/callback") {
    throw 'Google OAuth credentials or the localhost:5173 callback are missing.'
}

if ($ValidateSecretsOnly) { return }
& dotnet build (Join-Path $api 'Logonexus.Api.csproj') --nologo --verbosity quiet
if ($LASTEXITCODE -ne 0) { throw 'Could not build the Logonexus API.' }

$start = [System.Diagnostics.ProcessStartInfo]::new()
$start.FileName = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
$start.WorkingDirectory = $api
$start.UseShellExecute = $false
$start.Arguments = 'bin/Debug/net9.0/Logonexus.Api.dll'
$envVars = $start.EnvironmentVariables
$envVars['DOTNET_ENVIRONMENT'] = 'Development'
$envVars['ASPNETCORE_ENVIRONMENT'] = 'Development'
$envVars['ASPNETCORE_URLS'] = 'http://localhost:5000'
$envVars['FrontendUrl'] = $origin
$envVars['Google__ClientId'] = $google.client_id
$envVars['Google__ClientSecret'] = $google.client_secret
$envVars['AiService__Enabled'] = 'true'
$envVars['AiService__Provider'] = $AiProvider
if ($AiProvider -eq 'DeepSeek') {
    $envVars['AiService__DefaultModel'] = 'deepseek-flash'
    if ($keyFile) {
        $envVars.Remove('AiCredentials__DeepSeekApiKey')
        $envVars['AiCredentials__DeepSeekApiKeyFile'] = $keyFile
    }
} else {
    $envVars['AiService__DefaultModel'] = 'gemini-3.5-flash-lite'
    $envVars['AiService__DefaultEmbeddingModel'] = 'gemini-embedding-001'
    $envVars.Remove('AiCredentials__GeminiApiKey')
    $envVars['AiCredentials__GeminiApiKeyFile'] = $keyFile
}
$envVars['Logging__LogLevel__Microsoft.AspNetCore.Hosting.Diagnostics'] = 'Warning'
$envVars['Logging__LogLevel__Microsoft.AspNetCore.Authentication'] = 'Warning'
$process = [System.Diagnostics.Process]::Start($start)
try {
    $process.WaitForExit()
    if ($process.ExitCode -ne 0) { throw "API exited with code $($process.ExitCode)." }
} finally {
    $process.Dispose()
}
