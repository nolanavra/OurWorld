param(
    [Parameter(Mandatory=$true)][string]$Game,
    [Parameter(Mandatory=$true)][string]$Harmony,
    [string]$Output = (Join-Path $PSScriptRoot '../EarthGIS/Assemblies'),
    [string]$FrameworkReferences = ''
)
$ErrorActionPreference = 'Stop'
$Game = (Resolve-Path -LiteralPath $Game).Path
$Harmony = (Resolve-Path -LiteralPath $Harmony).Path
$version = Get-Content -LiteralPath (Join-Path $Game 'Version.txt') -TotalCount 1
if ($version -notmatch '^1\.7\.') { throw "Expected RimWorld 1.7, found $version" }
$sdkLine = dotnet --list-sdks | Select-Object -Last 1
if ($sdkLine -notmatch '^(\S+) \[(.+)\]$') { throw 'Install a .NET SDK.' }
$sdk = Join-Path $Matches[2] $Matches[1]
$csc = Join-Path $sdk 'Roslyn/bincore/csc.dll'
if (!$FrameworkReferences) {
    $dotnetRoot = Split-Path (Split-Path $sdk -Parent) -Parent
    $pack = Get-ChildItem (Join-Path $dotnetRoot 'packs/Microsoft.NETCore.App.Ref') -Directory |
        Where-Object Name -Like '10.*' | Sort-Object Name -Descending | Select-Object -First 1
    if (!$pack) { throw 'Install the .NET 10 SDK or pass the path to the .NET 10 reference DLLs.' }
    $FrameworkReferences = Join-Path $pack.FullName 'ref/net10.0'
}
$Output = (New-Item -Path $Output -ItemType Directory -Force).FullName
$assembly = Join-Path $Output 'EarthGIS.Core.dll'
$refs = Get-ChildItem -LiteralPath $FrameworkReferences -File -Filter '*.dll' |
    ForEach-Object { "/reference:$($_.FullName)" }
$sources = Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'Source') -Filter '*.cs' |
    ForEach-Object FullName
$gameRefs = @('Assembly-CSharp.dll', 'UnityStubs.dll', 'Waylith.dll', 'Waylith.UnityCompat.dll') |
    ForEach-Object { "/reference:$(Join-Path $Game $_)" }
dotnet $csc /nologo /noconfig /nostdlib+ /langversion:latest /target:library /optimize+ /deterministic+ `
    "/out:$assembly" $refs $gameRefs "/reference:$Harmony" $sources
if ($LASTEXITCODE -ne 0) { throw 'Earth GIS compilation failed.' }
Write-Output "Built $assembly"
