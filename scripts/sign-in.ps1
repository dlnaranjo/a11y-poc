<#
.SYNOPSIS
Makes a saved session: you sign in once, by hand, in a real Chrome window, and the scanner reuses that sign-in later.

.DESCRIPTION
The scanner never types a password and never handles a code from your phone. You do that yourself, here:

  1. This script opens a normal, visible Chrome window with a profile folder of its own, on the address you give.
  2. You sign in as you always do (for Microsoft, answer Yes to "Stay signed in?"), check that you see the application, and close ALL the
     Chrome windows of that profile. Closing it is what saves the cookies.
  3. The script writes profile.json next to the profile, with the hosts the session may be used on. Nothing else is stored by this script.

The profile folder holds cookies that are as good as a password. It lives outside the repository, by default in
%LOCALAPPDATA%\a11y-poc\profiles, and it must never be copied, committed or sent anywhere. Delete the folder to forget the session.

The service reads the same folder: start it with A11Y_PROFILES_DIR set to the folder printed here (the default is the same one),
and the web interface shows a "Saved session" choice. A scan with a saved session opens only the pages you list, never clicks or types,
and leaves the text of the pages out of its report.

.PARAMETER Name
A short name for the session: lowercase letters, digits and dashes, for example timelu-dev.

.PARAMETER Url
The address where the sign-in starts, for example https://timelu.azurewebsites.net. It must be https.

.PARAMETER AllowedHosts
The hosts the session may be used on. Default: the host of Url. A scan with this session refuses any other host.

.PARAMETER Note
A free text that the web interface can show next to the name.

.PARAMETER ProfilesDir
Where the sessions are kept. Default: the A11Y_PROFILES_DIR variable, or %LOCALAPPDATA%\a11y-poc\profiles.

.PARAMETER ChromePath
The full path of chrome.exe, when it is not in a standard place. Default: the standard places of Google Chrome.

.PARAMETER BlockedHosts
Hosts that must never get a saved session, for example production. Default: the A11Y_BLOCKED_HOSTS variable, or the production hosts of
NTSprint (app.ntsprint.com and api.app.ntsprint.com). The service refuses them too, whatever profile.json says.

.EXAMPLE
./scripts/sign-in.ps1 -Name timelu-dev -Url https://timelu.azurewebsites.net -Note "Timelu DEV, David"
#>
param(
    [Parameter(Mandatory)][string]$Name,
    [Parameter(Mandatory)][string]$Url,
    [string[]]$AllowedHosts,
    [string]$Note = '',
    [string]$ProfilesDir,
    [string]$ChromePath,
    [string[]]$BlockedHosts
)

# Works in Windows PowerShell 5.1 and in PowerShell 7: no three-argument Join-Path, no ConvertFrom-Json dates written back, no UTF-8 BOM.
$ErrorActionPreference = 'Stop'

if ($Name -notmatch '^[a-z0-9][a-z0-9-]{0,39}$') {
    throw 'The name must be 1 to 40 characters: lowercase letters, digits and dashes, starting with a letter or a digit.'
}

if (-not $ProfilesDir) {
    $ProfilesDir = if ($env:A11Y_PROFILES_DIR) { $env:A11Y_PROFILES_DIR } else { Join-Path (Join-Path $env:LOCALAPPDATA 'a11y-poc') 'profiles' }
}

if (-not $BlockedHosts) {
    $BlockedHosts = if ($env:A11Y_BLOCKED_HOSTS) {
        $env:A11Y_BLOCKED_HOSTS -split '[,; ]+' | Where-Object { $_ }
    } else {
        @('app.ntsprint.com', 'api.app.ntsprint.com')
    }
}
$blocked = @($BlockedHosts | ForEach-Object { $_.Trim().ToLowerInvariant() })

$address = $null
if (-not [Uri]::TryCreate($Url, [UriKind]::Absolute, [ref]$address) -or $address.Scheme -ne 'https' -or $address.UserInfo) {
    throw 'The address must be a full https address without a user name.'
}

if (-not $AllowedHosts) { $AllowedHosts = @($address.IdnHost) }
$hosts = @($AllowedHosts | ForEach-Object { $_.Trim().ToLowerInvariant() } | Where-Object { $_ } | Select-Object -Unique)
if ($hosts -notcontains $address.IdnHost.ToLowerInvariant()) {
    throw "The host of the address ($($address.IdnHost)) must be one of the allowed hosts."
}

foreach ($candidate in $hosts) {
    if ($blocked -contains $candidate) {
        throw "The host $candidate is on the blocked list. A saved session is never made for it."
    }
}

if ($ChromePath) {
    if (-not (Test-Path -LiteralPath $ChromePath)) { throw "chrome.exe was not found at $ChromePath" }
    $chrome = $ChromePath
} else {
    $chrome = @(
        (Join-Path $env:ProgramFiles 'Google\Chrome\Application\chrome.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Google\Chrome\Application\chrome.exe'),
        (Join-Path $env:LOCALAPPDATA 'Google\Chrome\Application\chrome.exe')
    ) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
    if (-not $chrome) { throw 'Google Chrome was not found. Install it, or pass its full path with -ChromePath.' }
}

$folder = Join-Path $ProfilesDir $Name
$browser = Join-Path $folder 'browser'
New-Item -ItemType Directory -Force -Path $browser | Out-Null

# Chrome holds this file while it runs. If it is held, the profile is open in a window already (this script run twice, or a scan right now).
$lock = Join-Path $browser 'lockfile'
if (Test-Path $lock) {
    try {
        $stream = [IO.File]::Open($lock, [IO.FileMode]::Open, [IO.FileAccess]::Write, [IO.FileShare]::ReadWrite)
        $stream.Dispose()
    } catch {
        throw 'This saved session is open in a Chrome window right now. Close that window and run the script again.'
    }
}

$file = Join-Path $folder 'profile.json'
$created = (Get-Date).ToUniversalTime().ToString('o')
if (Test-Path $file) {
    try {
        $before = (Get-Content -Raw $file | ConvertFrom-Json).createdAt
        # ConvertFrom-Json turns a date text into a date; keep it as the same kind of text.
        if ($before -is [datetime]) { $before = $before.ToUniversalTime().ToString('o') }
        if ($before) { $created = [string]$before }
    } catch { }
}

function Save-Profile([string]$lastSignIn) {
    $json = [ordered]@{
        name         = $Name
        allowedHosts = @($hosts)
        note         = $Note
        createdAt    = $created
        lastSignInAt = $lastSignIn
    } | ConvertTo-Json
    # UTF-8 without a byte order mark, the same in every PowerShell (Set-Content -Encoding utf8 adds one in 5.1).
    [IO.File]::WriteAllText($file, $json, (New-Object System.Text.UTF8Encoding($false)))
}

Save-Profile $null

Write-Host ''
Write-Host "Saved session: $Name"
Write-Host "Hosts it may be used on: $($hosts -join ', ')"
Write-Host "Folder: $folder"
Write-Host ''
Write-Host 'A Chrome window opens now. Sign in as you always do. For Microsoft, answer Yes to "Stay signed in?".'
Write-Host 'When you can see the application, close ALL the windows of that Chrome. Closing is what saves the sign-in.'
Write-Host 'This script waits until Chrome is closed.'
Write-Host ''

$process = Start-Process -FilePath $chrome -PassThru -ArgumentList @(
    "--user-data-dir=`"$browser`"", '--no-first-run', '--no-default-browser-check', $Url
)
$process.WaitForExit()

# Give the helper processes a moment to finish writing the cookies.
Start-Sleep -Seconds 2
Save-Profile ((Get-Date).ToUniversalTime().ToString('o'))

Write-Host ''
Write-Host "Chrome was closed. The saved session '$Name' is ready."
Write-Host "Start the service with A11Y_PROFILES_DIR set to: $ProfilesDir"
Write-Host "Then choose the saved session in the web interface, or send profile: $Name in the request."
Write-Host 'The sign-in lasts as long as the application and Microsoft allow. When a scan says the session is not signed in, run this script again.'
