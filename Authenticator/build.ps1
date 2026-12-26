# Builds the Authenticator server mod into a folder whose layout starts at the game folder:
#   SPT_Runtime/user/mods/Authenticator/...
# There is no package of its own: the mod ships in the SPT AUTH Host package (Auth Host/build.ps1 calls this script).
#
# -Spt picks the server line: 5.0 (default) or 4.1. Same source, the 4.1 build defines SPT41.
#   5.0: dist/stage         4.1: dist/stage-SPT4.1
# -SptRuntime is a SPT_Runtime folder of that server line (only its DLLs are referenced, nothing is written there).
param(
    [Parameter(Mandatory=$true)]
    [string]$SptRuntime,
    [ValidateSet('5.0', '4.1')]
    [string]$Spt = '5.0'
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$SptRuntime = (Resolve-Path -LiteralPath $SptRuntime).Path
$suffix = if ($Spt -eq '4.1') { '-SPT4.1' } else { '' }
$dist = Join-Path $root 'dist'
$out = Join-Path $dist "build$suffix"
$stageRoot = Join-Path $dist "stage$suffix"
$stageMod = Join-Path $stageRoot 'SPT_Runtime/user/mods/Authenticator'

foreach ($dir in @($out, $stageRoot)) {
    if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
}

# --no-incremental: obj/ is shared by both targets, a switch of -Spt must recompile everything
dotnet build (Join-Path $root 'src/Authenticator.csproj') -c Release --no-incremental "-p:SptRuntime=$SptRuntime" "-p:SptTarget=$Spt" -p:SptAuthUpdateTest=false -o $out
if ($LASTEXITCODE) { throw 'Authenticator build failed' }

New-Item -ItemType Directory -Force -Path $stageMod | Out-Null

# Managed assemblies only at top level (the SPT ModLoader loads every top-level .dll as a managed assembly)
$managed = @(
    'Authenticator.dll',
    'Microsoft.Data.Sqlite.dll',
    'SQLitePCLRaw.core.dll',
    'SQLitePCLRaw.batteries_v2.dll',
    'SQLitePCLRaw.provider.e_sqlite3.dll'
)
foreach ($file in $managed) {
    $source = Join-Path $out $file
    if (-not (Test-Path -LiteralPath $source)) { throw "Missing build output: $file" }
    Copy-Item -LiteralPath $source -Destination $stageMod
}

# Native SQLite only for Windows and Linux x64, in subfolders
foreach ($rid in @('win-x64', 'linux-x64')) {
    $native = Join-Path $out "runtimes/$rid/native"
    if (-not (Test-Path -LiteralPath $native)) { throw "Missing native SQLite for $rid" }
    $target = Join-Path $stageMod "runtimes/$rid/native"
    New-Item -ItemType Directory -Force -Path $target | Out-Null
    Copy-Item -Path (Join-Path $native '*') -Destination $target
}

foreach ($doc in @('README.md', 'README.en.md')) {
    Copy-Item -LiteralPath (Join-Path $root $doc) -Destination $stageMod
}

Write-Output "Built Authenticator in $stageMod"
