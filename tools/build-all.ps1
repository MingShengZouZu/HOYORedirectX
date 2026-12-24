# build-all.ps1 - Build HOYORedirectX (Core, NativeAOT Stub, WPF App, Uninstall, Setup) and run xUnit v3 tests.
# Usage: .\tools\build-all.ps1 [-SelfContained]
# ASCII-only script for PowerShell 5.1 / 7+ compatibility.
param(
    [switch]$SelfContained
)
$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root "dist"
$payload = Join-Path $dist "payload"
$scFlag = if ($SelfContained) { "true" } else { "false" }

if (Test-Path $dist) {
    Get-ChildItem -Path $dist -Force | ForEach-Object {
        if ($_.Name -eq "payload") {
            Get-ChildItem -Path $_.FullName -Force | Remove-Item -Recurse -Force
        } else {
            Remove-Item -Path $_.FullName -Recurse -Force
        }
    }
}
New-Item -ItemType Directory -Force -Path $payload | Out-Null

Push-Location $root
try {
    Write-Host "== 1/5 Build and run xUnit v3 tests =="
    dotnet build tests/HOYORedirectX.Core.Tests/HOYORedirectX.Core.Tests.csproj -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw "Tests build failed" }
    dotnet exec tests/HOYORedirectX.Core.Tests/bin/Release/net10.0-windows/HOYORedirectX.Core.Tests.dll
    if ($LASTEXITCODE -ne 0) { throw "Tests failed" }

    Write-Host "== 2/5 Publish NativeAOT stubw.exe =="
    dotnet publish src/HOYORedirectX.Stub/HOYORedirectX.Stub.csproj -c Release -r win-x64 -o (Join-Path $dist "stub") --nologo
    if ($LASTEXITCODE -ne 0) { throw "Stub NativeAOT publish failed" }
    Copy-Item (Join-Path $dist "stub\stubw.exe") (Join-Path $payload "stubw.exe") -Force

    Write-Host "== 3/5 Publish HOYORedirectX.exe (WPF, self-contained=$scFlag) =="
    dotnet publish src/HOYORedirectX.App/HOYORedirectX.App.csproj -c Release -r win-x64 --self-contained $scFlag -p:PublishSingleFile=true -o (Join-Path $dist "app") --nologo
    if ($LASTEXITCODE -ne 0) { throw "App publish failed" }
    Copy-Item (Join-Path $dist "app\HOYORedirectX.exe") (Join-Path $payload "HOYORedirectX.exe") -Force

    Write-Host "== 4/5 Publish Uninstall.exe (self-contained=$scFlag) =="
    dotnet publish src/HOYORedirectX.Uninstall/HOYORedirectX.Uninstall.csproj -c Release -r win-x64 --self-contained $scFlag -p:PublishSingleFile=true -o (Join-Path $dist "uninstall") --nologo
    if ($LASTEXITCODE -ne 0) { throw "Uninstall publish failed" }
    Copy-Item (Join-Path $dist "uninstall\Uninstall.exe") (Join-Path $payload "Uninstall.exe") -Force
    Copy-Item (Join-Path $dist "uninstall\Uninstall.exe") (Join-Path $dist "Uninstall.exe") -Force

    Write-Host "== 5/5 Pack payload.zip + Publish HOYORedirectX-Setup.exe + SHA256SUMS.txt =="
    $payloadZip = Join-Path $dist "payload.zip"
    if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }
    Compress-Archive -Path (Join-Path $payload "*") -DestinationPath $payloadZip -Force
    dotnet publish src/HOYORedirectX.Setup/HOYORedirectX.Setup.csproj -c Release -r win-x64 --self-contained $scFlag -p:PublishSingleFile=true "-p:PayloadZipPath=$payloadZip" -o $dist --nologo
    if ($LASTEXITCODE -ne 0) { throw "Setup publish failed" }

    $setupExe = Join-Path $dist "HOYORedirectX-Setup.exe"
    $uninstExe = Join-Path $dist "Uninstall.exe"
    $sums = @()
    foreach ($f in @($setupExe, $payloadZip, $uninstExe)) {
        if (Test-Path $f) {
            $h = (Get-FileHash -Algorithm SHA256 $f).Hash.ToLowerInvariant()
            $sums += ("{0}  {1}" -f $h, (Split-Path -Leaf $f))
        }
    }
    [IO.File]::WriteAllText((Join-Path $dist "SHA256SUMS.txt"), (($sums -join "`n") + "`n"), (New-Object Text.UTF8Encoding $false))

    # Clean intermediate publish folders and debug symbols from dist root
    foreach ($tmp in @("app", "stub", "uninstall", "payload")) {
        $p = Join-Path $dist $tmp
        if (Test-Path $p) { Remove-Item $p -Recurse -Force }
    }
    Get-ChildItem -Path $dist -Filter "*.pdb" -File | Remove-Item -Force

    Write-Host ""
    Write-Host "Build succeeded! Artifacts in: $dist"
    Get-ChildItem $dist -File | Select-Object Name, Length | Format-Table -AutoSize
}
finally {
    Pop-Location
}
