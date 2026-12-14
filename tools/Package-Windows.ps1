#Requires -Version 7.0
param([Parameter(Mandatory)][string] $Build, [Parameter(Mandatory)][string] $Archive)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $Build).ProviderPath
$stream = 'PrismViewer_Data/StreamingAssets'
$files = @('PrismViewer.exe', 'UnityCrashHandler64.exe', 'UnityPlayer.dll',
    "$stream/PrismData/prism_stage_media.json", "$stream/PrismData/prism_stage_video_catalog.json",
    "$stream/PrismTools/StageMedia/StageMedia.exe", "$stream/PrismTools/StageMedia/_internal/python312.dll",
    "$stream/PrismTools/ffmpeg/ffmpeg.exe", "$stream/PrismTools/vgmstream/vgmstream-cli.exe")
foreach ($name in $files) {
    if (!(Test-Path -LiteralPath (Join-Path $root $name) -PathType Leaf)) { throw "Missing $name" }
}
$zip = [IO.Compression.ZipFile]::Open($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Archive), 'Create')
try {
    foreach ($item in Get-ChildItem -LiteralPath $root -File -Recurse) {
        $name = [IO.Path]::GetRelativePath($root, $item.FullName).Replace('\','/')
        if ($name -notmatch '^(PrismViewer_Data/|D3D12/|MonoBleedingEdge/|PrismViewer.exe$|UnityCrashHandler64.exe$|UnityPlayer.dll$)') { continue }
        if ($name.StartsWith("$stream/")) {
            $part = $name.Substring($stream.Length + 1)
            if ($part -notmatch '^(BlenderReadyImport\.py|PrismBlender(Mv|Materials)\.py|prism_asset_index\.(cache|json)|PrismTools/(ffmpeg|vgmstream|StageMedia)/.+|PrismData/(lipsync/fuysos_fuyuko\.json|asset_catalog\.txt|prism_\w+\.(tsv|json|json.bin|bytes)))$') { continue }
        }
        if ($name -match '(\.pdb|\.mp4|\.usm|\.acb|\.meta|\.log|\.bak|\.pyc)$') { throw "Unexpected payload: $name" }
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$item.FullName,"PrismViewer/$name")
    }
    [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,(Join-Path $PSScriptRoot 'README-运行.txt'),'PrismViewer/README-运行.txt')
} finally { $zip.Dispose() }
