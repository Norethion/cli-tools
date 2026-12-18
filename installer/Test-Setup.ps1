$ErrorActionPreference = 'Stop'
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'This test requires an ephemeral GitHub-hosted runner.' }

$setup = (Get-Item 'artifacts\CliTools-*-win-x64-Setup.exe').FullName
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$settings = 'HKCU:\Software\Norethion\CliTools'
if ((Test-Path $settings) -or (Get-ItemProperty $run -Name CliTools -ErrorAction SilentlyContinue)) {
    throw 'A clean user profile is required.'
}
$options = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS /NORESTARTAPPLICATIONS'
$install = Start-Process -FilePath $setup -ArgumentList $options -WindowStyle Hidden -PassThru -Wait
if ($install.ExitCode) { throw "Installation failed ($($install.ExitCode))." }
$exe = Get-ItemPropertyValue $settings -Name Executable
if ((Get-ItemPropertyValue $run -Name CliTools) -ne ('"' + $exe + '" --startup')) {
    throw 'The startup entry is missing or incorrect.'
}

# An upgrade must preserve the choice to disable startup from the tray menu.
Remove-ItemProperty -LiteralPath $run -Name CliTools
$env:USER_PROFILE = Join-Path $env:RUNNER_TEMP 'CliToolsTest'
$env:CONFIG_DIR = Join-Path $env:USER_PROFILE 'config'
New-Item -ItemType Directory -Path $env:CONFIG_DIR -Force | Out-Null
Set-Content -LiteralPath (Join-Path $env:CONFIG_DIR 'language') -Value 'tr' -Encoding ascii
$env:LISTEN_URL = 'http://localhost:5098'
$first = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 5098)
$second = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 5099)
try {
    $first.Start()
    $second.Start()
    $upgrade = Start-Process -FilePath $setup -ArgumentList "$options /RESTARTINTRAY=1" -WindowStyle Hidden -PassThru
    if (!$upgrade.WaitForExit(60000) -or $upgrade.ExitCode) { throw 'The upgrade failed.' }
    if (Get-ItemProperty $run -Name CliTools -ErrorAction SilentlyContinue) { throw 'The upgrade changed the startup preference.' }
    for ($i = 0; $i -lt 20; $i++) {
        try {
            $health = Invoke-RestMethod -Uri 'http://localhost:5100/api/health' -NoProxy -TimeoutSec 2
            if ($health.ok) { break }
        } catch { Start-Sleep -Milliseconds 500 }
    }
    if (!$health.ok) { throw 'The dashboard did not start on port 5100.' }
    $tray = Get-CimInstance Win32_Process -Filter "Name = 'CliTools.exe'" | Where-Object { $_.ExecutablePath -eq $exe }
    if (!$tray -or $tray.CommandLine -notmatch '(?:^|\s)--startup(?:\s|$)') {
        throw 'The upgrade did not restart CliTools in tray-only mode.'
    }
    $page = Invoke-WebRequest -Uri 'http://localhost:5100/' -NoProxy -TimeoutSec 5
    if ($page.Content -notmatch 'lang="tr"' -or $page.Content -notmatch 'Paneli açmak') {
        throw 'The installed app did not load the saved Turkish interface.'
    }
}
finally {
    $first.Stop()
    $second.Stop()
    Get-Process -Name CliTools -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | Stop-Process
}
