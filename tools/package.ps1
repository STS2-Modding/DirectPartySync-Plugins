# Builds every plugin and puts them into dist\DirectPartySync-Plugins-<version>.zip (one folder per plugin).
# Needs DPS_DLL (the built DirectPartySync.dll) and STS2_PATH. Nothing is installed.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$names = 'Cvc', 'RitsuLib', 'BaseLib', 'ModConfig', 'SkinChanger', 'Voice', 'RelicRewardChoice'
$stage = Join-Path $root 'dist\DirectPartySync-Plugins'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null
$version = $null
foreach ($name in $names) {
    $id = "DirectPartySync.$name"
    $project = Join-Path $root "src\$id"
    dotnet build $project -c Release -nologo -v q
    if ($LASTEXITCODE) { exit 1 }
    $manifest = Join-Path $project "$id.json"
    $v = (Get-Content $manifest -Raw -Encoding UTF8 | ConvertFrom-Json).version
    if ($version -and $v -ne $version) { throw "$id is $v, the others are $version" }
    $version = $v
    $folder = Join-Path $stage $id
    New-Item -ItemType Directory -Force $folder | Out-Null
    Copy-Item (Join-Path $project "bin\Release\net9.0\$id.dll"), $manifest $folder
}
Copy-Item (Join-Path $root 'LICENSE') $stage
$zip = Join-Path $root "dist\DirectPartySync-Plugins-$version.zip"
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip
(Get-FileHash $zip -Algorithm SHA256).Hash.ToLower() + "  " + (Split-Path $zip -Leaf) | Set-Content (Join-Path $root 'dist\SHA256SUMS')
Write-Host "wrote $zip"
