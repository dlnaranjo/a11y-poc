<#
.SYNOPSIS
Starts the a11y-poc service and opens the web interface.

.DESCRIPTION
The service listens on this machine only (127.0.0.1). If A11Y_API_KEY is not set, a random key is made for this run and printed once;
type it on the sign in page. Press Ctrl+C in this window to stop the service.

.PARAMETER Port
The port to listen on. The default is 5088.

.PARAMETER NoBrowser
Do not open the web interface in the default browser.
#>
param(
    [int]$Port = 5088,
    [switch]$NoBrowser
)

$ErrorActionPreference = 'Stop'

if (-not $env:A11Y_API_KEY) {
    $bytes = New-Object byte[] 24
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $env:A11Y_API_KEY = -join ($bytes | ForEach-Object { $_.ToString('x2') })
    Write-Host "The API key for this run is: $($env:A11Y_API_KEY)"
}

# Saved sessions (see scripts/sign-in.ps1): the folder where they are kept, and the hosts they must never be used on.
if (-not $env:A11Y_PROFILES_DIR) {
    $env:A11Y_PROFILES_DIR = Join-Path (Join-Path $env:LOCALAPPDATA 'a11y-poc') 'profiles'
}
if (-not $env:A11Y_BLOCKED_HOSTS) {
    $env:A11Y_BLOCKED_HOSTS = 'app.ntsprint.com,api.app.ntsprint.com'
}

$env:ASPNETCORE_URLS = "http://127.0.0.1:$Port"
$address = "http://127.0.0.1:$Port/"
Write-Host "The web interface is at $address"

if (-not $NoBrowser) {
    Start-Process $address
}

dotnet run --project (Join-Path (Join-Path (Join-Path $PSScriptRoot '..') 'src') 'A11y.Api') --configuration Release
