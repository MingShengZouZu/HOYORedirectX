# e2e-stub.ps1 - Sandboxed end-to-end tests for NativeAOT stubw.exe (--shortcut, Before/After/OnGameExit, history) and CLI.
# Does NOT touch HKLM IFEO registry keys or any real game installation.
# ASCII-only script.
$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$payloadZip = Join-Path $root "dist\payload.zip"
$payloadDir = Join-Path $root "dist\payload"

if (-not (Test-Path $payloadZip) -and -not (Test-Path (Join-Path $payloadDir "stubw.exe"))) {
    throw "Missing dist/payload.zip. Run tools/build-all.ps1 first."
}

$sandbox = Join-Path ([IO.Path]::GetTempPath()) ("HOYORedirectX-e2e-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $sandbox | Out-Null

try {
    if (Test-Path $payloadZip) {
        Expand-Archive -Path $payloadZip -DestinationPath $sandbox -Force
    }
    else {
        Copy-Item (Join-Path $payloadDir "*") $sandbox -Recurse -Force
    }

    if (-not (Test-Path (Join-Path $sandbox "stubw.exe"))) { throw "stubw.exe missing in payload" }
    if (-not (Test-Path (Join-Path $sandbox "HOYORedirectX.exe"))) { throw "HOYORedirectX.exe missing in payload" }

    # Create marker scripts for BeforeGame, AfterGame, and OnGameExit
    $beforeBat = Join-Path $sandbox "before.cmd"
    $afterBat  = Join-Path $sandbox "after.cmd"
    $exitBat   = Join-Path $sandbox "onexit.cmd"
    $beforeOut = Join-Path $sandbox "before.txt"
    $afterOut  = Join-Path $sandbox "after.txt"
    $exitOut   = Join-Path $sandbox "onexit.txt"

    [IO.File]::WriteAllText($beforeBat, "@echo before>`"$beforeOut`"`r`n", [Text.Encoding]::ASCII)
    [IO.File]::WriteAllText($afterBat,  "@echo after>`"$afterOut`"`r`n",  [Text.Encoding]::ASCII)
    [IO.File]::WriteAllText($exitBat,   "@echo onexit>`"$exitOut`"`r`n",  [Text.Encoding]::ASCII)

    # Use system ping.exe (or cmd.exe) as a safe short-lived fake game process (~2s)
    $fakeGame = Join-Path $sandbox "FakeGame.cmd"
    [IO.File]::WriteAllText($fakeGame, "@ping -n 3 127.0.0.1 >nul`r`n", [Text.Encoding]::ASCII)

    # Write sandbox config.json with custom game + Before/After/OnGameExit targets
    $cfg = @{
        SchemaVersion = 3
        SelectedGameId = "custom_fake"
        CustomGames = @(
            @{ Id = "custom_fake"; DisplayName = "FakeGame"; ExeName = "FakeGame.cmd"; AccentHex = "#5B9AE8" }
        )
        Games = @{
            custom_fake = @{
                ExePath = $fakeGame
                ActiveProfileId = "default"
                Profiles = @(
                    @{
                        Id = "default"
                        Name = "E2E Preset"
                        LaunchMode = "BySelf"
                        TargetsCustomized = $true
                        Targets = @(
                            @{ Path = $beforeBat; Timing = "BeforeGame"; DelaySeconds = 0; Enabled = $true },
                            @{ Path = $afterBat;  Timing = "AfterGame";  DelaySeconds = 1; Enabled = $true },
                            @{ Path = $exitBat;   Timing = "OnGameExit"; DelaySeconds = 0; Enabled = $true }
                        )
                    }
                )
            }
        }
    }
    $cfgJson = $cfg | ConvertTo-Json -Depth 8
    [IO.File]::WriteAllText((Join-Path $sandbox "config.json"), $cfgJson, (New-Object Text.UTF8Encoding $false))

    Write-Host "== E2E 1/2: stubw.exe --shortcut full pipeline (Before -> Game -> After -> OnGameExit) =="
    $p = Start-Process -FilePath (Join-Path $sandbox "stubw.exe") -ArgumentList "--shortcut", "`"$fakeGame`"" -WorkingDirectory $sandbox -PassThru -Wait
    if ($p.ExitCode -ne 0) { throw "stubw.exe exited with $($p.ExitCode)" }

    # Wait briefly for cmd child scripts to flush
    for ($i = 0; $i -lt 20; $i++) {
        if ((Test-Path $beforeOut) -and (Test-Path $afterOut) -and (Test-Path $exitOut)) { break }
        Start-Sleep -Milliseconds 250
    }

    if (-not (Test-Path $beforeOut)) { throw "FAIL: before.txt not created" }
    if (-not (Test-Path $afterOut))  { throw "FAIL: after.txt not created" }
    if (-not (Test-Path $exitOut))   { throw "FAIL: onexit.txt not created" }

    $histPath = Join-Path $sandbox "launch-history.json"
    if (-not (Test-Path $histPath)) { throw "FAIL: launch-history.json not created" }
    $hist = Get-Content $histPath -Raw | ConvertFrom-Json
    if (-not $hist -or $hist.Count -lt 1) { throw "FAIL: launch-history.json is empty" }
    if (-not $hist[0].Succeeded) { throw "FAIL: launch-history record marked Succeeded=false" }
    Write-Host "  OK: BeforeGame, AfterGame, OnGameExit, and launch-history.json verified!"

    Write-Host "== E2E 2/2: HOYORedirectX.exe CLI (--version, --export, --import) =="
    $isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)
    if (-not $isAdmin) {
        Write-Host "  SKIP: HOYORedirectX.exe manifest requires elevation (runs automatically in elevated shell / CI)." -ForegroundColor Yellow
    }
    else {
        $appExe = Join-Path $sandbox "HOYORedirectX.exe"
        $exportFile = Join-Path $sandbox "exported.json"

        $pVer = Start-Process -FilePath $appExe -ArgumentList "--version" -WorkingDirectory $sandbox -PassThru -Wait -NoNewWindow
        if ($pVer.ExitCode -ne 0) { throw "CLI --version failed ($($pVer.ExitCode))" }

        $pExp = Start-Process -FilePath $appExe -ArgumentList "--export", "`"$exportFile`"" -WorkingDirectory $sandbox -PassThru -Wait -NoNewWindow
        if ($pExp.ExitCode -ne 0 -or -not (Test-Path $exportFile)) { throw "CLI --export failed" }

        $pImp = Start-Process -FilePath $appExe -ArgumentList "--import", "`"$exportFile`"" -WorkingDirectory $sandbox -PassThru -Wait -NoNewWindow
        if ($pImp.ExitCode -ne 0) { throw "CLI --import failed" }

        Write-Host "  OK: CLI --version / --export / --import verified!"
    }
    Write-Host "ALL E2E PASSED!" -ForegroundColor Green
}
finally {
    if (Test-Path $sandbox) { Remove-Item $sandbox -Recurse -Force -ErrorAction SilentlyContinue }
}
