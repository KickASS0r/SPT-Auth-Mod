# Builds SPT AUTH Host plus the server mods SptAuth.Server (console commands, clean stop, mod sync) and Authenticator
# (password sign-in, profile history) for the chosen server line.
#   -Spt 5.0 (default): dist/SPT.Auth.Host-<Version>.zip
#   -Spt 4.1          : dist/SPT.Auth.Host-<Version>-SPT4.1.zip
# -SptRuntime is a SPT_Runtime folder of that server line (only its DLLs are referenced, nothing is written there).
# The archive holds SPT_Runtime/..., README-Host.txt and the license files: unpack it into the SPT folder (the one that contains SPT_Runtime).
# Not README.txt: the launcher package puts its README.txt there, unpacking the host must not overwrite it.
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

# check: every interface text exists in all four languages (en, de, ru, zh)
$text = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Text.cs') -Raw
$table = $text.Substring($text.IndexOf('Table = new()'))
$rows = [regex]::Matches($table, '\["(\w+)"\]\s*=\s*\[(.*?)\],\s*(?=\[|\};)', 'Singleline')
if ($rows.Count -lt 10) { throw "Text.cs: language table not found" }
foreach ($row in $rows) {
    $strings = [regex]::Matches($row.Groups[2].Value, '"(?:[^"\\]|\\.)*"')
    $empty = @($strings | Where-Object { $_.Value -eq '""' })
    if ($strings.Count -ne 4 -or $empty.Count) { throw "Text.cs: key '$($row.Groups[1].Value)' needs 4 non-empty languages, has $($strings.Count)" }
}
Write-Output "Text check: $($rows.Count) keys in 4 languages"

$dist = if ($Spt -eq '4.1') { Join-Path $PSScriptRoot 'dist/SPT4.1' } else { Join-Path $PSScriptRoot 'dist' }
$destination = Join-Path $dist 'SPT_Runtime'
$project = Join-Path $PSScriptRoot 'AuthHost.csproj'

[xml]$versionXml = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../Auth Server/Version.props') -Raw
$version = [string]$versionXml.Project.PropertyGroup.SptAuthVersion
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Version.props: '$version' is not MAJOR.MINOR.PATCH" }

if (Test-Path -LiteralPath $destination) {
    Remove-Item -LiteralPath $destination -Recurse -Force
}
New-Item -ItemType Directory -Path $destination -Force | Out-Null

# "false" on the command line wins over an environment variable left from a test
dotnet publish $project -c Release -p:SptAuthUpdateTest=false -o $destination
if ($LASTEXITCODE) { throw 'Host publish failed' }

$module = Join-Path $destination 'user/mods/SptAuth.Server'
# --no-incremental: obj/ is shared by both targets (and by the launcher build), a switch of -Spt must recompile everything
dotnet build (Join-Path $PSScriptRoot '../Auth Server/AuthServer.csproj') -c Release --no-incremental "-p:SptRuntime=$runtime" "-p:SptTarget=$Spt" -o $module
if ($LASTEXITCODE) { throw 'Server mod build failed' }

& (Join-Path $PSScriptRoot '../Authenticator/build.ps1') -Spt $Spt -SptRuntime $runtime
Copy-Item -LiteralPath (Join-Path $PSScriptRoot "../Authenticator/dist/stage$suffix/SPT_Runtime/user/mods/Authenticator") -Destination (Join-Path $destination 'user/mods') -Recurse

$readme = Join-Path $dist 'README-Host.txt'
# the version comes from the project file, so the read-me cannot go stale
$utf8 = New-Object System.Text.UTF8Encoding($false)
$readmeText = [System.IO.File]::ReadAllText((Join-Path $PSScriptRoot 'README-release.txt'))
if (-not $readmeText.Contains('{VERSION}')) { throw 'README-release.txt has no {VERSION}' }
# the guide exists twice: the text blocks of the read-mes and the two languages in the package must be the same, line by line
$languages = [regex]::Match($readmeText, '(?s)=+ DEUTSCH =+\r?\n(.*?)\r?\n=+ ENGLISH =+\r?\n(.*?)\r?\n=+ LINKS / LICENSE')
if (-not $languages.Success) { throw 'README-release.txt: headings DEUTSCH, ENGLISH and LINKS / LICENSE not found' }
$part = 0
foreach ($name in 'README.md', 'README.en.md') {
    $guide = [regex]::Match([System.IO.File]::ReadAllText((Join-Path $PSScriptRoot $name)), '(?s)```text\r?\n(.*?)\r?\n```')
    if (-not $guide.Success) { throw "$name has no text block" }
    $part++
    $lines = @($guide.Groups[1].Value.Trim() -split '\r?\n')
    $packaged = @($languages.Groups[$part].Value.Trim() -split '\r?\n')
    $different = @(Compare-Object $lines $packaged -CaseSensitive -SyncWindow 0 | Select-Object -First 6 | ForEach-Object { "$($_.SideIndicator) $($_.InputObject)" })
    if ($different) { throw "$name (<=) and README-release.txt (=>) differ:`n$($different -join "`n")" }
}
[System.IO.File]::WriteAllText($readme, $readmeText.Replace('{VERSION}', $version), $utf8)

# MIT requires the license text in every copy; same names and content in the launcher and the host package
$license = Join-Path $dist 'LICENSE-SPT-AUTH.txt'
$notices = Join-Path $dist 'LICENSE-SPT-AUTH-ThirdParty.txt'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../Auth Launcher/LICENSE') -Destination $license -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../Auth Launcher/THIRD-PARTY-NOTICES.txt') -Destination $notices -Force

$archive = Join-Path (Join-Path $PSScriptRoot 'dist') "SPT.Auth.Host-$version$suffix.zip"
Compress-Archive -LiteralPath @($destination, $readme, $license, $notices) -DestinationPath $archive -Force

# check: no file of this archive may land on a file another SPT AUTH package or SPT itself ships in the game folder
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [System.IO.Compression.ZipFile]::OpenRead($archive)
try {
    $clash = $zip.Entries | Where-Object { $_.FullName -notmatch '[\\/]' -and $_.Name -notin 'README-Host.txt', 'LICENSE-SPT-AUTH.txt', 'LICENSE-SPT-AUTH-ThirdParty.txt' }
    # check: an update must keep the settings, accounts and sync rules of the server
    $data = $zip.Entries | Where-Object { $_.FullName -match '[\\/](config\.json|sync\.json|data[\\/].*)$' }
    if ($data) { throw "Archive would overwrite server data: $($data.FullName -join ', ')" }
    if (-not ($zip.Entries | Where-Object { $_.FullName -match 'mods[\\/]Authenticator[\\/]Authenticator\.dll$' })) { throw 'Archive has no Authenticator' }
    if ($clash) { throw "Archive has top-level files that would overwrite others: $($clash.FullName -join ', ')" }
} finally { $zip.Dispose() }

Write-Output "Built SPT AUTH Host in $destination"
Write-Output "Release archive: $archive"
