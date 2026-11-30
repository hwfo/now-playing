#requires -Version 7.0
param(
    [switch]$Test
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$testProject = Join-Path $root 'tests\NowPlaying.Tests\NowPlaying.Tests.csproj'

Get-Process NowPlaying -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $root 'dist') -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $root 'obj') -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $root 'bin') -Recurse -Force -ErrorAction SilentlyContinue

dotnet publish (Join-Path $root 'NowPlaying.csproj') -c Release -p:UseSharedCompilation=false -nodeReuse:false
if ($LASTEXITCODE -ne 0) { throw "Publish failed with exit code $LASTEXITCODE" }

if ($Test) {
    dotnet build $testProject -c Release -p:UseSharedCompilation=false -nodeReuse:false
    if ($LASTEXITCODE -ne 0) { throw "Test build failed with exit code $LASTEXITCODE" }
    dotnet run --project $testProject -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw "Unit tests failed with exit code $LASTEXITCODE" }
}

Get-Item (Join-Path $root 'dist\NowPlaying.exe') | Select-Object FullName, Length
