# ClarityForge release build: self-contained win-x64 single-file publishes.
# Output: installer\publish\ui\ClarityForge.exe and installer\publish\cli\ClarityForge.exe
# Then compile the installer: ISCC installer\ClarityForge.iss   (from repo root)
#
# ISCC lives at:  "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root

try {
    dotnet publish "src\UI\ClarityForge.UI.csproj" `
        -c Release -r win-x64 `
        --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -o "installer\publish\ui"
    if ($LASTEXITCODE -ne 0) { throw "UI publish failed ($LASTEXITCODE)" }

    dotnet publish "src\Cli\ClarityForge.Cli.csproj" `
        -c Release -r win-x64 `
        --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -o "installer\publish\cli"
    if ($LASTEXITCODE -ne 0) { throw "CLI publish failed ($LASTEXITCODE)" }

    foreach ($pair in @(@("installer\publish\ui", "UI"), @("installer\publish\cli", "CLI"))) {
        $exe = Join-Path $pair[0] "ClarityForge.exe"
        $size = [math]::Round((Get-Item $exe).Length / 1MB, 1)
        Write-Host "Published $exe ($size MB) [$($pair[1])]"
    }

    $iscc = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    if (Test-Path $iscc) {
        & $iscc "installer\ClarityForge.iss"
        if ($LASTEXITCODE -ne 0) { throw "ISCC failed ($LASTEXITCODE)" }
        Get-ChildItem "installer\Output\ClarityForge-Setup-*.exe" |
            Sort-Object LastWriteTime -Descending | Select-Object -First 1 |
            ForEach-Object { Write-Host "Installer: $($_.FullName)" }
    } else {
        Write-Warning "ISCC not found - publishes ready, compile installer manually"
    }
}
finally {
    Pop-Location
}
