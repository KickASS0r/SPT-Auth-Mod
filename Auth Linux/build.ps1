# Builds SPT AUTH for Linux plus the server mods SptAuth.Server and Authenticator for the chosen server line.
#   -Spt 5.0 (default): dist/SPT.Auth.Linux-<Version>.zip
#   -Spt 4.1          : dist/SPT.Auth.Linux-<Version>-SPT4.1.zip
# -SptRuntime is a SPT_Runtime folder of that server line (only its DLLs are referenced, nothing is written there).
# The archive is unpacked into the SPT folder (the one that contains SPT_Runtime).
param(
    [Parameter(Mandatory=$true)]
    [string]$SptRuntime,
    [ValidateSet('5.0', '4.1')]
    [string]$Spt = '5.0'
)

$ErrorActionPreference = 'Stop'
$runtime = (Resolve-Path -LiteralPath $SptRuntime).Path
$suffix = if ($Spt -eq '4.1') { '-SPT4.1' } else { '' }
$coreVersion = (Get-Item -LiteralPath (Join-Path $runtime 'SPTarkov.Server.Core.dll')).VersionInfo.ProductVersion
if (-not $coreVersion.StartsWith("$Spt.")) { throw "'$runtime' is SPT $coreVersion, not $Spt" }
[xml]$versionXml = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../Auth Server/Version.props') -Raw
$version = [string]$versionXml.Project.PropertyGroup.SptAuthVersion
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Version.props: '$version' is not MAJOR.MINOR.PATCH" }

$stage = Join-Path $PSScriptRoot "dist/stage$suffix"
if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
$tool = Join-Path $stage 'sptauth-linux'
$mods = Join-Path $stage 'SPT_Runtime/user/mods'
New-Item -ItemType Directory -Path $tool, $mods -Force | Out-Null

# --no-incremental is not known to publish, so obj/ of the other line is removed first
$obj = Join-Path $PSScriptRoot 'obj'
if (Test-Path -LiteralPath $obj) { Remove-Item -LiteralPath $obj -Recurse -Force }
dotnet publish (Join-Path $PSScriptRoot 'AuthLinux.csproj') -c Release -r linux-x64 "-p:SptTarget=$Spt" -p:SptAuthUpdateTest=false -o $tool
if ($LASTEXITCODE) { throw 'Publish failed' }

dotnet build (Join-Path $PSScriptRoot '../Auth Server/AuthServer.csproj') -c Release --no-incremental "-p:SptRuntime=$runtime" "-p:SptTarget=$Spt" -p:LinuxPackage=true -o (Join-Path $mods 'SptAuth.Server')
if ($LASTEXITCODE) { throw 'Server mod build failed' }
& (Join-Path $PSScriptRoot '../Authenticator/build.ps1') -Spt $Spt -SptRuntime $runtime
Copy-Item -LiteralPath (Join-Path $PSScriptRoot "../Authenticator/dist/stage$suffix/SPT_Runtime/user/mods/Authenticator") -Destination $mods -Recurse

# .NET stores string literals as UTF-16: the dll must carry the GUID of the Linux entry on the Forge
$guidText = [System.Text.Encoding]::Unicode.GetBytes('com.kickass0r.sptauthlinux')
$dllHex = [System.BitConverter]::ToString([System.IO.File]::ReadAllBytes((Join-Path $mods 'SptAuth.Server/SptAuth.Server.dll')))
if (-not $dllHex.Contains([System.BitConverter]::ToString($guidText))) { throw 'SptAuth.Server.dll was built without the GUID of the Linux package' }

$utf8 = New-Object System.Text.UTF8Encoding($false)
function Write-Unix([string]$path, [string]$text) { [System.IO.File]::WriteAllText($path, $text.Replace("`r`n", "`n"), $utf8) }
foreach ($file in @('install-linux.sh', '.'), @('sptauth.service', 'sptauth-linux')) {
    Write-Unix (Join-Path (Join-Path $stage $file[1]) $file[0]) ([System.IO.File]::ReadAllText((Join-Path $PSScriptRoot $file[0])))
}
$readme = foreach ($name in 'README.md', 'README.en.md') { [System.IO.File]::ReadAllText((Join-Path $PSScriptRoot $name)) }
Write-Unix (Join-Path $stage 'README-Linux.md') ("Version $version`n`n" + ($readme -join "`n---`n`n"))
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../Auth Launcher/LICENSE') -Destination (Join-Path $stage 'LICENSE-SPT-AUTH.txt')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../Auth Launcher/THIRD-PARTY-NOTICES.txt') -Destination (Join-Path $stage 'LICENSE-SPT-AUTH-ThirdParty.txt')

# written by hand: Compress-Archive of Windows PowerShell stores "\" in the names, which Linux does not take for folders
$archive = Join-Path $PSScriptRoot "dist/SPT.Auth.Linux-$version$suffix.zip"
if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive -Force }
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$zip = [System.IO.Compression.ZipFile]::Open($archive, 'Create')
try {
    foreach ($file in Get-ChildItem -LiteralPath $stage -Recurse -File -Force) {
        $name = $file.FullName.Substring($stage.Length + 1).Replace('\', '/')
        [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, $name, 'Optimal')
    }
} finally { $zip.Dispose() }

# checks: the parts are there, an update keeps the data of the server, scripts have Unix line ends
$zip = [System.IO.Compression.ZipFile]::OpenRead($archive)
try {
    $names = @($zip.Entries | ForEach-Object { $_.FullName })
    foreach ($need in 'install-linux.sh', 'sptauth-linux/SPT.Auth.Linux', 'sptauth-linux/sptauth.service', 'SPT_Runtime/user/mods/SptAuth.Server/SptAuth.Server.dll',
        'SPT_Runtime/user/mods/Authenticator/Authenticator.dll', 'SPT_Runtime/user/mods/Authenticator/runtimes/linux-x64/native/libe_sqlite3.so') {
        if ($names -notcontains $need) { throw "Archive has no $need" }
    }
    if ($data = $names -match '/(config\.json|sync\.json|data/.*)$') { throw "Archive would overwrite server data: $($data -join ', ')" }
} finally { $zip.Dispose() }
foreach ($script in 'install-linux.sh', 'sptauth-linux/sptauth.service') {
    if ([System.IO.File]::ReadAllText((Join-Path $stage $script)).Contains("`r")) { throw "$script has Windows line ends" }
}
Write-Output "Release archive: $archive"
