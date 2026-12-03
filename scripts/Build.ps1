param(
    [Parameter(Mandatory=$true)][string]$GameDir,
    [Parameter(Mandatory=$true)][string]$NgxRoot,
    [Parameter(Mandatory=$true)][string]$StreamlineRoot,
    [string]$Dotnet = 'dotnet',
    # Empty lets CMake choose the newest installed Visual Studio generator.
    [string]$Generator = ''
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
& $Dotnet build (Join-Path $root 'src/managed/BigWalkDLSS.csproj') -c Release "-p:GameDir=$GameDir" --nologo
if ($LASTEXITCODE -ne 0) { throw 'Managed build failed.' }
$native = Join-Path $root 'build/native'
$generatorArgs = if ($Generator) { @('-G', $Generator) } else { @() }
# An inherited non-Visual Studio CMAKE_GENERATOR (for example Ninja) rejects -A x64.
$inheritedGenerator = $env:CMAKE_GENERATOR
if (-not $Generator -and $inheritedGenerator -and $inheritedGenerator -notlike 'Visual Studio*') { $env:CMAKE_GENERATOR = $null }
try { cmake -S (Join-Path $root 'src/native') -B $native @generatorArgs -A x64 "-DNGX_ROOT=$NgxRoot" "-DSTREAMLINE_ROOT=$StreamlineRoot" }
finally { $env:CMAKE_GENERATOR = $inheritedGenerator }
if ($LASTEXITCODE -ne 0) { throw 'Native CMake configuration failed.' }
cmake --build $native --config Release --parallel 2
if ($LASTEXITCODE -ne 0) { throw 'Native build failed.' }
Write-Output 'Build complete. Run scripts/Package.ps1 to create the release ZIP.'
