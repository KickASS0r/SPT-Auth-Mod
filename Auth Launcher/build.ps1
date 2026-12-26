# Builds SPT AUTH (one launcher exe for SPT 4.1 and 5.0) plus the SptAuth.Server mod for the chosen server line.
#   -Spt 5.0 (default): dist/SPT.Auth.Launcher-<Version>.zip
#   -Spt 4.1          : dist/SPT.Auth.Launcher-<Version>-SPT4.1.zip
#   -Linux           : the launcher for Linux instead, dist/SPT.Auth.Launcher-Linux-<Version>[-SPT4.1].zip
# -SptRuntime is a SPT_Runtime folder of that server line (only its DLLs are referenced, nothing is written there).
param(
    [Parameter(Mandatory=$true)]
    [string]$SptRuntime,
    [ValidateSet('5.0', '4.1')]
    [string]$Spt = '5.0',
    [switch]$Linux
)

$ErrorActionPreference = 'Stop'

$runtime = (Resolve-Path -LiteralPath $SptRuntime).Path
$suffix = if ($Spt -eq '4.1') { '-SPT4.1' } else { '' }
$core = Join-Path $runtime 'SPTarkov.Server.Core.dll'
if (-not (Test-Path -LiteralPath $core)) { throw "No SPTarkov.Server.Core.dll in '$runtime'" }
$coreVersion = (Get-Item -LiteralPath $core).VersionInfo.ProductVersion
if (-not $coreVersion.StartsWith("$Spt.")) { throw "'$runtime' is SPT $coreVersion, not $Spt" }
$dist = if ($Spt -eq '4.1') { Join-Path $PSScriptRoot 'dist/SPT4.1' } else { Join-Path $PSScriptRoot 'dist' }
if ($Linux) { $dist = Join-Path $PSScriptRoot "dist/Linux$suffix" }
$destination = Join-Path $dist 'SPT_Runtime'
$project = Join-Path $PSScriptRoot 'SptAuthLauncher.csproj'

[xml]$versionXml = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../Auth Server/Version.props') -Raw
$version = [string]$versionXml.Project.PropertyGroup.SptAuthVersion
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Version.props: '$version' is not MAJOR.MINOR.PATCH" }

if (Test-Path -LiteralPath $destination) {
    Remove-Item -LiteralPath $destination -Recurse -Force
}

New-Item -ItemType Directory -Path $destination -Force | Out-Null

if ($Linux) {
    # self-contained: players do not have to install .NET; "false" wins over an environment variable left from a test
    dotnet publish $project -c Release -r linux-x64 --self-contained true -p:SptAuthUpdateTest=false -o $destination
} else {
    # "false" on the command line wins over an environment variable left from a test
    dotnet publish $project -c Release -p:SptAuthUpdateTest=false -o $destination
}

if ($LASTEXITCODE) {
    throw 'Launcher publish failed'
}

$program = 'SPT.Auth.Launcher.exe'
if ($Linux) {
    # named like SPT's own SPT.Launcher.Linux, it lies next to the Windows files
    $program = 'SPT.Auth.Launcher.Linux'
    Rename-Item -LiteralPath (Join-Path $destination 'SPT.Auth.Launcher') -NewName $program
}

Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'assets/logo.png') -Destination $destination

$module = Join-Path $destination 'user/mods/SptAuth.Server'

# --no-incremental: obj/ is shared by both targets, a switch of -Spt must recompile everything
dotnet build (Join-Path $PSScriptRoot '../Auth Server/AuthServer.csproj') -c Release --no-incremental "-p:SptRuntime=$runtime" "-p:SptTarget=$Spt" "-p:LinuxLauncherPackage=$($Linux.IsPresent)" -o $module

if ($LASTEXITCODE) {
    throw 'Server mod build failed'
}

if ($Linux) {
    # .NET stores string literals as UTF-16: the dll must carry the GUID of the launcher for Linux on the Forge
    $guidText = [System.Text.Encoding]::Unicode.GetBytes('com.kickass0r.sptauthlauncherlinux')
    $dllHex = [System.BitConverter]::ToString([System.IO.File]::ReadAllBytes((Join-Path $module 'SptAuth.Server.dll')))
    if (-not $dllHex.Contains([System.BitConverter]::ToString($guidText))) { throw 'SptAuth.Server.dll was built without the GUID of the launcher for Linux' }
}

$readme = Join-Path $dist $(if ($Linux) { 'README-Launcher-Linux.txt' } else { 'README.txt' })

# the version comes from the project file, so the read-me cannot go stale
$utf8 = New-Object System.Text.UTF8Encoding($false)
$readmeText = [System.IO.File]::ReadAllText((Join-Path $PSScriptRoot $(if ($Linux) { 'README-release-linux.txt' } else { 'README-release.txt' })))
if (-not $readmeText.Contains('{VERSION}')) { throw 'The read-me has no {VERSION}' }
[System.IO.File]::WriteAllText($readme, $readmeText.Replace('{VERSION}', $version), $utf8)

# MIT requires the license text in every copy; same names and content in the launcher and the host package
$license = Join-Path $dist 'LICENSE-SPT-AUTH.txt'
$notices = Join-Path $dist 'LICENSE-SPT-AUTH-ThirdParty.txt'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE') -Destination $license -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'THIRD-PARTY-NOTICES.txt') -Destination $notices -Force

$archive = Join-Path (Join-Path $PSScriptRoot 'dist') "SPT.Auth.Launcher$(if ($Linux) { '-Linux' })-$version$suffix.zip"

if (-not $Linux) {
    Compress-Archive -LiteralPath @($destination, $readme, $license, $notices) -DestinationPath $archive -Force
} else {
    # written by hand: Compress-Archive stores "\" in the names and no execute permission
    if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive -Force }
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::Open($archive, 'Create')
    try {
        foreach ($file in Get-ChildItem -LiteralPath $dist -Recurse -File -Force) {
            $name = $file.FullName.Substring($dist.Length + 1).Replace('\', '/')
            $entry = [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, $name, 'Optimal')
            $mode = if ($file.Name -eq $program) { 0x81ED } else { 0x81A4 }   # regular file, 755 or 644
            $entry.ExternalAttributes = [System.BitConverter]::ToInt32([System.BitConverter]::GetBytes([uint32]($mode * 65536)), 0)
        }
    } finally { $zip.Dispose() }
    # unzip honours the permissions only in archives marked as made on Unix (upper byte of "version made by" = 3)
    $bytes = [System.IO.File]::ReadAllBytes($archive)
    $end = $bytes.Length - 22
    if ([System.BitConverter]::ToUInt32($bytes, $end) -ne 0x06054b50) { throw 'Archive has no end record' }
    $at = [System.BitConverter]::ToUInt32($bytes, $end + 16)
    for ($i = [System.BitConverter]::ToUInt16($bytes, $end + 10); $i -gt 0; $i--) {
        if ([System.BitConverter]::ToUInt32($bytes, $at) -ne 0x02014b50) { throw 'Archive directory is damaged' }
        $bytes[$at + 5] = 3
        $at += 46 + [System.BitConverter]::ToUInt16($bytes, $at + 28) + [System.BitConverter]::ToUInt16($bytes, $at + 30) + [System.BitConverter]::ToUInt16($bytes, $at + 32)
    }
    [System.IO.File]::WriteAllBytes($archive, $bytes)
}

Write-Output "Built SPT AUTH in $destination"
Write-Output "Release archive: $archive"
