# Builds SPT AUTH (one launcher exe for SPT 4.1 and 5.0) plus the SptAuth.Server mod for the chosen server line.
#   -Spt 5.0 (default): dist/SPT.Auth.Launcher-<Version>.zip
#   -Spt 4.1          : dist/SPT.Auth.Launcher-<Version>-SPT4.1.zip
# -SptRuntime is a SPT_Runtime folder of that server line (only its DLLs are referenced, nothing is written there).
param(
    [Parameter(Mandatory=$true)]
    [string]$SptRuntime,
    [ValidateSet('5.0', '4.1')]
    [string]$Spt = '5.0'
)

$ErrorActionPreference = 'Stop'

$runtime = (Resolve-Path -LiteralPath $SptRuntime).Path
$suffix = if ($Spt -eq '4.1') { '-SPT4.1' } else { '' }
$core = Join-Path $runtime 'SPTarkov.Server.Core.dll'
if (-not (Test-Path -LiteralPath $core)) { throw "No SPTarkov.Server.Core.dll in '$runtime'" }
$coreVersion = (Get-Item -LiteralPath $core).VersionInfo.ProductVersion
if (-not $coreVersion.StartsWith("$Spt.")) { throw "'$runtime' is SPT $coreVersion, not $Spt" }
$dist = if ($Spt -eq '4.1') { Join-Path $PSScriptRoot 'dist/SPT4.1' } else { Join-Path $PSScriptRoot 'dist' }
$destination = Join-Path $dist 'SPT_Runtime'
$project = Join-Path $PSScriptRoot 'SptAuthLauncher.csproj'

[xml]$versionXml = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../Auth Server/Version.props') -Raw
$version = [string]$versionXml.Project.PropertyGroup.SptAuthVersion
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Version.props: '$version' is not MAJOR.MINOR.PATCH" }

if (Test-Path -LiteralPath $destination) {
    Remove-Item -LiteralPath $destination -Recurse -Force
}

New-Item -ItemType Directory -Path $destination -Force | Out-Null

dotnet publish $project -c Release -o $destination

if ($LASTEXITCODE) {
    throw 'Launcher publish failed'
}

Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'assets/logo.png') -Destination $destination

$module = Join-Path $destination 'user/mods/SptAuth.Server'

# --no-incremental: obj/ is shared by both targets, a switch of -Spt must recompile everything
dotnet build (Join-Path $PSScriptRoot '../Auth Server/AuthServer.csproj') -c Release --no-incremental "-p:SptRuntime=$runtime" "-p:SptTarget=$Spt" -o $module

if ($LASTEXITCODE) {
    throw 'Server mod build failed'
}

$readme = Join-Path $dist 'README.txt'

# the version comes from the project file, so the read-me cannot go stale
$utf8 = New-Object System.Text.UTF8Encoding($false)
$readmeText = [System.IO.File]::ReadAllText((Join-Path $PSScriptRoot 'README-release.txt'))
if (-not $readmeText.Contains('{VERSION}')) { throw 'README-release.txt has no {VERSION}' }
[System.IO.File]::WriteAllText($readme, $readmeText.Replace('{VERSION}', $version), $utf8)

# MIT requires the license text in every copy; same names and content in the launcher and the host package
$license = Join-Path $dist 'LICENSE-SPT-AUTH.txt'
$notices = Join-Path $dist 'LICENSE-SPT-AUTH-ThirdParty.txt'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE') -Destination $license -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'THIRD-PARTY-NOTICES.txt') -Destination $notices -Force

$archive = Join-Path (Join-Path $PSScriptRoot 'dist') "SPT.Auth.Launcher-$version$suffix.zip"

Compress-Archive -LiteralPath @($destination, $readme, $license, $notices) -DestinationPath $archive -Force

Write-Output "Built SPT AUTH in $destination"
Write-Output "Release archive: $archive"
