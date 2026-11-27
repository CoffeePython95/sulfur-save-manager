param(
    [string]$GameDir = "",
    [string]$Dotnet = "",
    [switch]$Install
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$project = Join-Path $root "SulfurSaveManager.csproj"

if (-not $GameDir) {
    if ($env:SULFUR_DIR) {
        $GameDir = $env:SULFUR_DIR
    } elseif (Test-Path "E:\SteamLibrary\steamapps\common\SULFUR") {
        $GameDir = "E:\SteamLibrary\steamapps\common\SULFUR"
    } elseif (Test-Path "C:\Program Files (x86)\Steam\steamapps\common\SULFUR") {
        $GameDir = "C:\Program Files (x86)\Steam\steamapps\common\SULFUR"
    } else {
        throw "Could not find SULFUR. Pass -GameDir `"<path to game>`" or set SULFUR_DIR."
    }
}

$managed = Join-Path $GameDir "Sulfur_Data\Managed"
if (-not (Test-Path (Join-Path $managed "PerfectRandom.Sulfur.Core.dll"))) {
    throw "PerfectRandom.Sulfur.Core.dll was not found in '$managed'. Check -GameDir."
}

$bepinex = Join-Path $GameDir "BepInEx"
if (-not (Test-Path (Join-Path $bepinex "core\BepInEx.dll"))) {
    throw "BepInEx was not found in '$bepinex'. Install BepInEx 5 into the game first."
}

if (-not $Dotnet) {
    $candidates = @(
        (Join-Path $env:USERPROFILE "AppData\Local\Microsoft\dotnet\dotnet.exe"),
        (Join-Path $env:ProgramFiles "dotnet\dotnet.exe")
    )
    foreach ($candidate in $candidates) {
        if (Test-Path $candidate) {
            $Dotnet = $candidate
            break
        }
    }
}

if (-not $Dotnet) {
    $command = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($command) {
        $Dotnet = $command.Source
    }
}

if (-not $Dotnet -or -not (Test-Path $Dotnet)) {
    throw "dotnet was not found. Install the .NET SDK or pass -Dotnet `"<path to dotnet.exe>`"."
}

Write-Host "Building Sulfur Save Manager..."
& $Dotnet build $project -c Release --nologo "-p:GameDir=$GameDir"
if ($LASTEXITCODE -ne 0) {
    throw "dotnet build failed with exit code $LASTEXITCODE."
}

$assembly = Join-Path $root "bin\Release\netstandard2.1\SulfurSaveManager.dll"
if (-not (Test-Path $assembly)) {
    throw "Build succeeded but '$assembly' was not produced."
}

$dist = Join-Path $root "dist\SulfurSaveManager"
if (Test-Path $dist) {
    Remove-Item $dist -Recurse -Force
}

New-Item -ItemType Directory -Force -Path $dist | Out-Null
Copy-Item $assembly $dist

Write-Host "Package: $dist"

if ($Install) {
    $target = Join-Path $bepinex "plugins\SulfurSaveManager"
    if (Test-Path $target) {
        Remove-Item $target -Recurse -Force
    }

    New-Item -ItemType Directory -Force -Path $target | Out-Null
    Copy-Item (Join-Path $dist "*") $target -Recurse
    Write-Host "Installed to: $target"
    Write-Host "Restart SULFUR. Check BepInEx\LogOutput.log for 'Sulfur Save Manager'."
}
