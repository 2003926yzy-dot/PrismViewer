#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
$project = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$work = Join-Path $project 'Temp/StageMediaBuild'
$tools = Join-Path $project 'Assets/StreamingAssets/PrismTools'
New-Item -Type Directory -Force -Path $work | Out-Null
python -m PyInstaller --noconfirm --onedir --noupx --exclude-module tkinter --exclude-module _tkinter --log-level WARN --name StageMedia --distpath $tools --workpath $work --specpath $work (Join-Path $PSScriptRoot 'stage_media.py')
if ($LASTEXITCODE) { throw 'Failed to build StageMedia.exe' }
$target = Join-Path $tools 'StageMedia'
Copy-Item (Join-Path $PSScriptRoot 'WannaCRI-LICENCE.txt') -Destination $target
@"
import importlib.metadata as meta, pathlib, shutil, sys
target = pathlib.Path(sys.argv[1])
shutil.copyfile(pathlib.Path(sys.base_prefix)/'LICENSE.txt', target/'Python-LICENSE.txt')
for name in ['ffmpeg-python', 'future', 'python-json-logger', 'pyinstaller']:
    dist = meta.distribution(name)
    path = next(p for p in dist.files if p.name in ['LICENSE','LICENSE.txt','COPYING','COPYING.txt'])
    shutil.copyfile(dist.locate_file(path), target/(name + '-LICENSE.txt'))
"@ | python - $target
if ($LASTEXITCODE) { throw 'Failed to collect licenses' }
