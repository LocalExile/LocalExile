# Builds a player's release: artifacts\release\LocalExile-v<version>-win-x64.zip and its .sha256, or -linux-x64 under pwsh on
# Linux (Agents/docs/dev/releases.md).
# The release workflow runs this; it also runs by hand in a clean checkout (it builds in place: bin\ and obj\ of Release).
# It needs the .NET SDK and npm, and neither the client nor extracted data\: a package never holds game files, and this refuses one that does.
# The tracked community DAT schema (data\schema\) is not a game file and is shipped for the Gateway's merged mod content.
#   -Version <x.y.z[-pre]>   required
param([Parameter(Mandatory)][string]$Version)

$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') { throw "version '$Version' is not x.y.z or x.y.z-pre" }
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
Set-Location $repo

# Pinned: a new version changes the URL and the hash together. Node's hash is in nodejs.org's SHASUMS256.txt.
$nodeVersion = '24.19.0'
$nodeUrl = "https://nodejs.org/dist/v$nodeVersion/node-v$nodeVersion-win-x64.zip"
$nodeSha = '57f71ab3652e797d84acddc79c81cc9ff1c6ddb2a1974cdb83f00fee9bff4c73'
# Run under pwsh on Linux this builds the linux-x64 package: native servers and Node from its own archive, with the client
# under Proton (src/LocalExile/ClientLaunch.cs). Windows PowerShell has no $IsLinux.
$runtime = if ($IsLinux) { 'linux-x64' } else { 'win-x64' }
$shell = if ($IsLinux) { 'pwsh' } else { 'powershell' }
if ($IsLinux) {
    $nodeUrl = "https://nodejs.org/dist/v$nodeVersion/node-v$nodeVersion-linux-x64.tar.xz"
    $nodeSha = '14b342e71204f811bde6153be8e04b62aef63c236fef92b55f9c83154b409647'
}

$out = Join-Path $repo 'artifacts\release'
$name = "LocalExile-v$Version-$runtime"
# The zip's one folder has no version in its name: extracting a new zip beside the old folder updates it.
$package = Join-Path $out 'LocalExile'
$downloads = Join-Path $out 'downloads'
if (Test-Path $package) { Remove-Item $package -Recurse -Force }
New-Item -ItemType Directory -Force $package, $downloads | Out-Null

function Step([string]$message) { Write-Host "[$(Get-Date -Format 'HH:mm:ss')] $message" }
function Check-Exit([string]$what) { if ($LASTEXITCODE -ne 0) { throw "$what failed (exit $LASTEXITCODE)" } }
function Copy-Into([string]$source, [string]$relative) {
    $target = Join-Path $package $relative
    New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
    Copy-Item $source $target -Recurse -Force
}
function Get-Pinned([string]$url, [string]$sha, [string]$file) {
    $path = Join-Path $downloads $file
    if (-not (Test-Path $path) -or (Get-FileHash $path -Algorithm SHA256).Hash -ne $sha) {
        Step "downloading $url ..."
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        $progress = $ProgressPreference; $ProgressPreference = 'SilentlyContinue'
        Invoke-WebRequest $url -OutFile $path -UseBasicParsing
        $ProgressPreference = $progress
    }
    if ((Get-FileHash $path -Algorithm SHA256).Hash -ne $sha) { throw "$file does not have the pinned hash" }
    $path
}

$commit = (git rev-parse HEAD).Trim()
Check-Exit 'git rev-parse'
# English only: no folders of translated compiler messages (Roslyn's satellite assemblies) in app\.
$properties = @('-c', 'Release', "-p:Version=$Version", "-p:InformationalVersion=$Version+$commit", '-p:SatelliteResourceLanguages=en', '-v', 'q', '-nologo')

# Modules compile against the Gateway, and copy nothing of it. Each goes into its own bin\.
Step 'building the solution in Release ...'
dotnet build GameServer.slnx @properties
Check-Exit 'dotnet build'

# One shared folder, one runtime: the servers and GamePack, the release's extraction. It finds Tools\ooz above its folder.
$app = Join-Path $package 'app'
foreach ($project in 'src\GameServer.Patch', 'src\GameServer.Auth', 'src\GameServer.Gateway', 'scripts\re\game-pack') {
    Step "publishing $project ..."
    dotnet publish $project.Replace('\', [IO.Path]::DirectorySeparatorChar) @properties -r $runtime --self-contained true -o $app
    Check-Exit "dotnet publish $project"
}

Step 'publishing LocalExile.exe ...'
dotnet publish (Join-Path $repo 'src\LocalExile') @properties -r $runtime --self-contained true -p:PublishSingleFile=true -p:DebugType=embedded -o $package
Check-Exit 'dotnet publish src\LocalExile'

# The modules as the Gateway loads them: each one's manifest and other files, and its bin\ without the build's leftovers.
Step 'copying modules and leagues ...'
Get-ChildItem Modules -Recurse -File | Where-Object {
    $relative = $_.FullName.Substring($repo.Length + 1).Replace('/', '\')
    $relative -notmatch '\\obj\\' -and $_.Extension -notin '.cs', '.csproj', '.props'
} | ForEach-Object { Copy-Into $_.FullName $_.FullName.Substring($repo.Length + 1) }
# No mods ship: Waypoint installs them from LocalExile-Mods. The empty folder is where they go, and what the Gateway watches;
# a maintainer's own installed mods stay out of the package.
New-Item -ItemType Directory -Force (Join-Path $package 'Mods\Binaries') | Out-Null
Copy-Into 'Leagues' 'Leagues'
Get-ChildItem (Join-Path $package 'Leagues') -Recurse -Directory -Filter Binaries | Remove-Item -Recurse -Force

# The servers build data\*.db from sql\ (Agents\docs\dev\databases.md).
Copy-Into 'sql' 'sql'

# The community DAT schema decodes merged mod tables and mod areas in the Gateway; it is tracked in git, not extracted.
Copy-Into 'data\schema' 'data\schema'
Copy-Into 'scripts\re\divination_cards.py' 'scripts\re\divination_cards.py'
Get-ChildItem 'scripts\re\divination' -Filter '*.py' -File | ForEach-Object {
    Copy-Into $_.FullName (Join-Path 'scripts\re\divination' $_.Name)
}

# The bundled runtime of the extraction (Node, for GamePack's Oodle decoder), and the manifest with each entry's program.
Step 'bundling Node ...'
if ($IsLinux) {
    $unpacked = Join-Path $downloads 'node'
    if (Test-Path $unpacked) { Remove-Item $unpacked -Recurse -Force }
    New-Item -ItemType Directory -Force $unpacked | Out-Null
    & tar -xJf (Get-Pinned $nodeUrl $nodeSha "node-$nodeVersion-linux-x64.tar.xz") -C $unpacked --strip-components=1
    Check-Exit 'tar'
    Copy-Into (Join-Path $unpacked 'bin/node') 'Tools/node/node'
    Copy-Into (Join-Path $unpacked 'LICENSE') 'app/licenses/node-LICENSE.txt'
}
else {
# Only these two: the rest is npm, with paths too long for Expand-Archive in Windows PowerShell.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$nodeZip = [IO.Compression.ZipFile]::OpenRead((Get-Pinned $nodeUrl $nodeSha "node-$nodeVersion.zip"))
try {
    foreach ($item in @(@('node.exe', 'Tools\node\node.exe'), @('LICENSE', 'app\licenses\node-LICENSE.txt'))) {
        $target = Join-Path $package $item[1]
        New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
        [IO.Compression.ZipFileExtensions]::ExtractToFile($nodeZip.GetEntry("node-v$nodeVersion-win-x64/$($item[0])"), $target, $true)
    }
}
finally { $nodeZip.Dispose() }
}
Push-Location Tools\ooz
npm ci --omit=dev --no-audit --no-fund
Check-Exit 'npm ci'
Pop-Location
Copy-Into 'Tools\ooz\ooz_worker.mjs' 'Tools\ooz\ooz_worker.mjs'
Copy-Into 'Tools\ooz\package.json' 'Tools\ooz\package.json'
Copy-Into 'Tools\ooz\node_modules' 'Tools\ooz\node_modules'

$exported = Join-Path $out 'extract-manifest.exported.json'
# Only what the servers read: the client tables and the generated ones are in client.db, built from sql\.
& $shell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $repo 'scripts\dev\extract-data.ps1') -ExportManifest $exported -Servers
Check-Exit 'extract-data.ps1 -ExportManifest'
# Parsed first: Windows PowerShell's ConvertFrom-Json passes a whole array down a pipeline as one object.
$parsed = Get-Content $exported -Raw | ConvertFrom-Json
$entries = @(foreach ($entry in $parsed) {
    $exe = $null
    $arguments = @($entry.Args)
    if ($entry.Runner -eq 'dotnet') {
        # run --project <folder> [--] <arguments>: the folder's published program, with the arguments.
        $folder = $arguments[2]
        $project = @(Get-ChildItem $folder -Filter *.csproj)
        if ($project.Count -ne 1) { throw "$($entry.Name): no single project in $folder" }
        $exe = if ($IsLinux) { "app/$($project[0].BaseName)" } else { "app\$($project[0].BaseName).exe" }
        if (-not (Test-Path (Join-Path $package $exe))) { throw "$($entry.Name): $exe was not published" }
        $arguments = @($arguments | Select-Object -Skip 4)
    }
    else { throw "$($entry.Name): a release ships no Python; a Servers entry of extract-data.ps1 must be a published program" }
    [ordered]@{ Name = $entry.Name; Outputs = @($entry.Outputs); Runner = $entry.Runner; Exe = $exe; Args = $arguments; Version = $entry.Version; Needs = @($entry.Needs) }
})
ConvertTo-Json -Depth 4 -InputObject $entries | Set-Content (Join-Path $package 'Tools\extract-manifest.json') -Encoding ascii
Remove-Item $exported

# Licenses, and what GPL-2.0 asks: where this exact source is.
Copy-Into 'LICENSE' 'app\licenses\LICENSE.txt'
Copy-Into 'THIRD-PARTY-NOTICES.md' 'app\licenses\THIRD-PARTY-NOTICES.md'
Copy-Into 'Tools\ooz\node_modules\ooz-wasm\LICENSE' 'app\licenses\ooz-wasm-LICENSE.txt'
Set-Content (Join-Path $package 'app\licenses\SOURCE.txt') "LocalExile $Version is built from https://github.com/LocalExile/LocalExile/tree/$commit" -Encoding ascii
Copy-Into $(if ($IsLinux) { 'scripts\release\README-player-linux.txt' } else { 'scripts\release\README-player.txt' }) 'README.txt'
[ordered]@{ version = $Version; commit = $commit; client = '3.29.3c'; runtime = $runtime } | ConvertTo-Json |
    Set-Content (Join-Path $package 'release.json') -Encoding ascii

# What must hold before anything goes out.
Step 'checking the package ...'
$launcher = Join-Path $package $(if ($IsLinux) { 'LocalExile' } else { 'LocalExile.exe' })
$reported = (& $launcher version).Trim()
if ($reported -ne "$Version+$commit") { throw "LocalExile.exe reports version '$reported'" }
$command = (& $launcher client-command).Trim()
if ($command -cne ('Client\Game.patched.exe --patching-server 127.0.0.1:12995'.Replace('\', [IO.Path]::DirectorySeparatorChar))) { throw "the client would start as: $command" }
$bad = @(Get-ChildItem $package -Recurse -File | Where-Object {
    $relative = $_.FullName.Substring($package.Length + 1).Replace('/', '\')
    $_.Extension -in '.ggpk', '.bin', '.dat', '.dat64', '.datc64', '.pfx', '.key', '.pem', '.db' -or
    $_.Name -like 'PathOfExile*.exe' -or $_.Name -in 'Game.exe', 'Game.patched.exe', 'Game_x64.exe' -or ($_.Name -like '*secret*' -and $_.Extension -ne '.dll' -and $relative -notlike 'sql\*') -or $_.Name -like 'login-keys*' -or
    ($relative -like 'data\*' -and $relative -notin 'data\schema\schema.min.json', 'data\schema\LICENSE') -or $relative -like 'Client\*'
})
if ($bad.Count) { throw "the package must not hold: $(($bad | Select-Object -First 10 | ForEach-Object { $_.FullName.Substring($package.Length + 1) }) -join ', ')" }
foreach ($required in 'app\GameServer.Gateway.exe', 'app\GameServer.Auth.exe', 'app\GameServer.Patch.exe', 'app\GamePack.exe',
    'Tools\node\node.exe', 'Tools\ooz\node_modules\ooz-wasm\package.json', 'Modules\Core\Game\bin\game.dll',
    'data\schema\schema.min.json', 'data\schema\LICENSE', 'sql\base\auth\accounts.sql', 'sql\base\world\server_level_areas.sql') {
    $relative = if ($IsLinux) { $required -replace '\.exe$', '' } else { $required }
    if (-not (Test-Path (Join-Path $package $relative))) { throw "the package misses $required" }
}

# The checks ran the launcher, which writes Config\localexile.conf where it is missing: the player's first start writes
# their own. Then no empty folder (left by a copy or a build) goes in the zip.
Remove-Item (Join-Path $package 'Config\localexile.conf') -ErrorAction SilentlyContinue
do {
    $empty = @(Get-ChildItem $package -Recurse -Directory -Force | Where-Object { -not (Get-ChildItem $_.FullName -Force | Select-Object -First 1) })
    $empty | Remove-Item -Force
} while ($empty.Count)

Step 'compressing ...'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = Join-Path $out "$name.zip"
if (Test-Path $zip) { Remove-Item $zip }
[IO.Compression.ZipFile]::CreateFromDirectory($package, $zip, [IO.Compression.CompressionLevel]::Optimal, $true)
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content "$zip.sha256" "$hash  $name.zip" -Encoding ascii
Step "built $zip ($([int]((Get-Item $zip).Length / 1MB)) MB), sha256 $hash"
