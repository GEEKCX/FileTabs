<#
.SYNOPSIS
    Publish FileTabs for the portable single-file build or the installer build.

.DESCRIPTION
    Portable: self-contained single file in
    bin\Release\net10.0-windows\win-x64\publish.

    Installer: self-contained directory publish with PublishReadyToRun in
    bin\Release\net10.0-windows\win-x64\publish-dir. installer.iss packages
    that directory, so the installed app no longer pays the single-file
    self-extraction cost on every cold start.

    dotnet on PATH may be a runtime without an SDK (for example
    C:\Program Files\dotnet). Publish needs the SDK, so probe
    FILETABS_DOTNET, common install locations, then PATH.
#>
param(
    [ValidateSet("Portable", "Installer")]
    [string]$Target = "Portable"
)

$dotnet = $null
foreach ($candidate in @(
    $env:FILETABS_DOTNET,
    "D:\Programs\dotnet\dotnet.exe",
    "$env:ProgramFiles\dotnet\dotnet.exe"
)) {
    if ($candidate -and (Test-Path $candidate)) { $dotnet = $candidate; break }
}
if (-not $dotnet) {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd -and (& $cmd.Source --list-sdks 2>$null)) { $dotnet = $cmd.Source }
}
if (-not $dotnet) {
    Write-Error "No dotnet with an SDK found. Set FILETABS_DOTNET to its full path."
    exit 1
}
Write-Host "using dotnet: $dotnet"

$repoRoot = $PSScriptRoot
$portableDir = Join-Path $repoRoot "bin\Release\net10.0-windows\win-x64\publish"
$installerDir = Join-Path $repoRoot "bin\Release\net10.0-windows\win-x64\publish-dir"

# Single-file publish pulls Microsoft.NET.ILLink.Tasks on first use. This
# machine has no NuGet sources configured, so restore explicitly against
# nuget.org; otherwise a fresh machine or a cleared package cache fails with
# NU1100 before publish ever starts.
if ($Target -eq "Installer") {
    # A directory publish needs every managed DLL next to the exe. Clear the
    # output first so files left over from an older publish cannot be packed
    # into the installer.
    if (Test-Path $installerDir) {
        Remove-Item $installerDir -Recurse -Force
    }

    & $dotnet restore FileTabs.csproj `
        -r win-x64 `
        -p:PublishSingleFile=false `
        -p:PublishReadyToRun=true `
        --source "https://api.nuget.org/v3/index.json" `
        -v minimal

    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    & $dotnet publish FileTabs.csproj `
        -c Release `
        -r win-x64 `
        --self-contained true `
        --no-restore `
        -p:PublishSingleFile=false `
        -p:PublishReadyToRun=true `
        -p:DebugType=none `
        --output $installerDir `
        -v minimal

    if ($LASTEXITCODE -eq 0) {
        Write-Host ""
        Write-Host "Published installer payload to $installerDir"
        Write-Host "Compile installer.iss with Inno Setup (ISCC) to build the setup exe."
    }
}
else {
    & $dotnet restore FileTabs.csproj `
        -r win-x64 `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:PublishReadyToRun=true `
        -p:EnableCompressionInSingleFile=false `
        --source "https://api.nuget.org/v3/index.json" `
        -v minimal

    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    & $dotnet publish FileTabs.csproj `
        -c Release `
        -r win-x64 `
        --self-contained true `
        --no-restore `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:PublishReadyToRun=true `
        -p:EnableCompressionInSingleFile=false `
        -p:DebugType=none `
        -v minimal

    if ($LASTEXITCODE -eq 0) {
        Write-Host ""
        Write-Host "Published to $(Resolve-Path $portableDir)"
    }
}
