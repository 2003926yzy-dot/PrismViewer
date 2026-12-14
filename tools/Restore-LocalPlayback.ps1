#Requires -Version 5.1
param(
    [Parameter(Mandatory)]
    [string] $SourceBuild,
    [string] $TargetBuild = $PSScriptRoot
)

$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $SourceBuild).ProviderPath
$target = (Resolve-Path -LiteralPath $TargetBuild).ProviderPath
if ([string]::Equals($source, $target, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'SourceBuild and TargetBuild must be different folders.'
}

$streaming = 'PrismViewer_Data/StreamingAssets'
$sourceAssets = Join-Path $source $streaming
$targetAssets = Join-Path $target $streaming
foreach ($root in @($source, $target)) {
    if (!(Test-Path -LiteralPath (Join-Path $root 'PrismViewer.exe') -PathType Leaf)) {
        throw "PrismViewer.exe was not found in $root"
    }
}
$required = @(
    'PrismTools/ffmpeg/ffmpeg.exe',
    'PrismTools/vgmstream/vgmstream-cli.exe',
    'PrismData/sos-stage-screen.mp4',
    'PrismData/StageVideo'
)
foreach ($path in $required) {
    if (!(Test-Path -LiteralPath (Join-Path $sourceAssets $path))) {
        throw "Missing local playback dependency: $path"
    }
}

foreach ($path in @('PrismTools', 'PrismData/StageVideo', 'PrismData/sos-stage-screen.mp4')) {
    $from = Get-Item -LiteralPath (Join-Path $sourceAssets $path)
    $to = Join-Path $targetAssets $path
    if ($from.PSIsContainer) {
        New-Item -ItemType Directory -Path $to -Force | Out-Null
        Get-ChildItem -LiteralPath $from.FullName -Force |
            Copy-Item -Destination $to -Recurse -Force
    }
    else {
        Copy-Item -LiteralPath $from.FullName -Destination $to -Force
    }
}

Write-Output "Restored local playback and recording files for $target"
