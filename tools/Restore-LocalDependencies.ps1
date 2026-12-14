#Requires -Version 7.0
param(
    [Parameter(Mandatory)]
    [string] $SourceProject
)

$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $SourceProject).ProviderPath
$destination = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).ProviderPath
if ([string]::Equals($source, $destination, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'SourceProject must be a separate PrismViewer project.'
}

$dependencies = @(
    'Assets/MagicaCloth2',
    'Assets/MagicaCloth2.meta',
    'Assets/RecoveredShaders',
    'Assets/RecoveredShaders.meta',
    'Assets/StreamingAssets/PrismData',
    'Assets/StreamingAssets/PrismData.meta',
    'Assets/StreamingAssets/PrismTools',
    'Assets/StreamingAssets/PrismTools.meta',
    'Assets/StreamingAssets/RecoveredShaders',
    'Assets/StreamingAssets/RecoveredShaders.meta',
    'Assets/StreamingAssets/prism_asset_index.json',
    'Assets/StreamingAssets/prism_asset_index.json.meta'
)

foreach ($path in $dependencies) {
    if (!(Test-Path -LiteralPath (Join-Path $source $path))) {
        throw "Missing local dependency: $path"
    }
}

foreach ($path in $dependencies) {
    $from = Get-Item -LiteralPath (Join-Path $source $path)
    $to = Join-Path $destination $path
    if ($from.PSIsContainer) {
        New-Item -ItemType Directory -Path $to -Force | Out-Null
        Get-ChildItem -LiteralPath $from.FullName -Force |
            Where-Object { $_.Name -notin @('StageVideo', 'StageVideo.meta', 'sos-stage-screen.mp4',
                'sos-stage-screen.mp4.meta', 'prism_stage_media.json', 'prism_stage_media.json.meta') } |
            Copy-Item -Destination $to -Recurse -Force
    }
    else {
        Copy-Item -LiteralPath $from.FullName -Destination $to -Force
    }
}

Write-Output "Restored local dependencies for $destination"
