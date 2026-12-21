# Builds UQ Builder and installs it for the current user, one copy per Revit version.
#   .\setup\install.ps1                 # every installed Revit (2025, 2026)
#   .\setup\install.ps1 -Versions 2026  # one version
#   .\setup\install.ps1 -Uninstall
# Revit must be restarted to load a new build; a running Revit keeps the old DLL locked.
param(
    [string[]]$Versions = @('2025', '2026'),
    [switch]$Uninstall,
    [switch]$NoBuild
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\UQ.Revit\UQ.Revit.csproj'
$manifestTemplate = Join-Path $PSScriptRoot 'UQBuilder.addin'

foreach ($v in $Versions) {
    $addins = Join-Path $env:APPDATA "Autodesk\Revit\Addins\$v"
    $target = Join-Path $env:APPDATA "UNIQUBE\UQBuilder\$v"
    $manifest = Join-Path $addins 'UQBuilder.addin'

    if ($Uninstall) {
        if (Test-Path $manifest) { Remove-Item $manifest }
        if (Test-Path $target) { Remove-Item $target -Recurse }
        Write-Host "Revit $v : UQ Builder removed"
        continue
    }
    if (-not (Test-Path "C:\Program Files\Autodesk\Revit $v\RevitAPI.dll")) {
        Write-Host "Revit $v : not installed, skipped"
        continue
    }
    if (-not $NoBuild) {
        dotnet build $project -c Release "-p:RevitVersion=$v" -nologo -v q
        if ($LASTEXITCODE -ne 0) { throw "build for Revit $v failed" }
    }
    $bin = Join-Path $root "src\UQ.Revit\bin\Release\$v"
    New-Item -ItemType Directory -Force $target | Out-Null
    try {
        Copy-Item (Join-Path $bin '*') $target -Recurse -Force
    } catch {
        throw "Revit $v : cannot replace $target ($($_.Exception.Message)). Close Revit $v and run the installer again."
    }
    New-Item -ItemType Directory -Force $addins | Out-Null
    $xml = (Get-Content $manifestTemplate -Raw).Replace('{ASSEMBLY}', (Join-Path $target 'UQ.Revit.dll'))
    [IO.File]::WriteAllText($manifest, $xml, (New-Object Text.UTF8Encoding $false))
    Write-Host "Revit $v : UQ Builder installed in $target"
}
