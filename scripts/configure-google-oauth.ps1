# Register only the path. The API reads the original JSON on each startup.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$directory = 'documents/Test screets'
$files = @(Get-ChildItem -LiteralPath (Join-Path $root $directory) -File -Filter 'client_secret*.json')
if ($files.Count -ne 1) {
    throw "Expected exactly one client_secret*.json in $directory."
}
$file = $files[0]
if ($file.Name -match "['`r`n]" -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Use a regular Google OAuth JSON file without quotes or line breaks in its name.'
}
try {
    $web = ([IO.File]::ReadAllText($file.FullName) | ConvertFrom-Json -ErrorAction Stop).web
} catch {
    throw 'Unable to read the Google OAuth web client JSON.'
}
if ([string]::IsNullOrWhiteSpace($web.client_id) -or [string]::IsNullOrWhiteSpace($web.client_secret)) {
    throw 'The Google OAuth web client JSON is missing the client ID or secret.'
}

$envFile = Join-Path $root '.env'
$entry = "GOOGLE_OAUTH_CLIENT_FILE='./$directory/$($file.Name)'"
$current = if (Test-Path -LiteralPath $envFile) { [IO.File]::ReadAllText($envFile) } else { '' }
$pattern = [regex]'(?m)^[ \t]*(?:export[ \t]+)?GOOGLE_OAUTH_CLIENT_FILE[ \t]*=[^\r\n]*'
if ($pattern.Matches($current).Count -gt 1) { throw 'Multiple GOOGLE_OAUTH_CLIENT_FILE entries in .env.' }
if ($pattern.IsMatch($current)) {
    $updated = $pattern.Replace($current, [Text.RegularExpressions.MatchEvaluator]{ param($match) $entry })
} else {
    $newline = if ($current.Contains("`r`n")) { "`r`n" } else { "`n" }
    if ($current -and !$current.EndsWith("`n")) { $current += $newline }
    $updated = $current + $entry + $newline
}
if ($updated -cne $current) {
    [IO.File]::WriteAllText($envFile, $updated, [Text.UTF8Encoding]::new($false))
}
Write-Host 'Google OAuth JSON path configured for Docker Compose. No credential values were copied.'
