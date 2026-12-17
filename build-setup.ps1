param([ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version = '1.0.0')

$ErrorActionPreference = 'Stop'
$runtime = '10.0.16'
$compiler = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (!$compiler) { $compiler = (Get-Command ISCC.exe).Source }

Push-Location $PSScriptRoot
try {
    dotnet test CliTools.slnx -c Release
    if ($LASTEXITCODE) { throw "Testler tamamlanamadi ($LASTEXITCODE)." }

    dotnet publish src/CliTools.Web -c Release -r win-x64 --self-contained true -o artifacts/app `
        -p:Version=$Version -p:RuntimeFrameworkVersion=$runtime -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false `
        -p:ContinuousIntegrationBuild=true
    if ($LASTEXITCODE) { throw "Yayin olusturulamadi ($LASTEXITCODE)." }

    $packages = (dotnet nuget locals global-packages --list) -replace '^.+?:\s*', ''
    & $compiler /Q "/DAppVersion=$Version" "/DPackages=$packages" "/DRuntime=$runtime" installer\CliTools.iss
    if ($LASTEXITCODE) { throw "Kurulum olusturulamadi ($LASTEXITCODE)." }

    $setup = Get-Item -LiteralPath "artifacts\CliTools-$Version-win-x64-Setup.exe"
    $hash = (Get-FileHash -LiteralPath $setup.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $($setup.Name)`n" | Set-Content -Encoding Ascii -NoNewline -LiteralPath "$($setup.FullName).sha256"
    $setup.FullName
}
finally {
    Pop-Location
}
