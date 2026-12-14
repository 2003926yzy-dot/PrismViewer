# PrismViewer

PrismViewer 是一个 Unity 项目，提供角色与服装预览、舞台播放以及 FBX 和 Blender 导出。这个仓库保存 Windows 版 2026-12-14 的应用源码、Unity 工程配置和 Blender 脚本。

## 下载 Windows 版

在 [GitHub Releases](https://github.com/2003926yzy-dot/PrismViewer/releases/latest) 下载 Windows x64 压缩包，完整解压后双击 `PrismViewer.exe`。需要本机安装 Windows 版 SONG for PRISM，并在当前账户下用游戏完成所需资源的下载。

- 自动读取 DMM Game Player 的安装记录和游戏缓存。可用 `-prismGameRoot`、`-prismBundleRoot` 显式指定安装目录和下载目录。
- 伴奏和台屏视频取自本机游戏。首次播放时自动处理所选舞台，后续播放复用校验过的缓存。关闭程序后可删除 `%USERPROFILE%\AppData\LocalLow\DefaultCompany\PrismViewer\StageVideo\v1` 释放空间。
- 程序包内置音频解码、台屏转换和 60 fps 录制工具。播放及录制无需旧版 PrismViewer、Unity、Python 或单独安装 FFmpeg。生成 Blender 工程仍需本机 Blender。
- 当前支持 28 首目录 MV（含《SOS》）。游戏尚未下载的资源需先在游戏内下载。

## 在本地打开源码工程

1. 安装包含 Windows Build Support 的 Unity **6000.0.16f1**。
2. 从已有的 PrismViewer 工程恢复本地依赖。录制代码依赖这个工程中带有外部步进接口的 Magica Cloth 2 版本。

   ```powershell
   pwsh -File .\tools\Restore-LocalDependencies.ps1 -SourceProject 'D:\path\to\PrismViewer_code'
   ```

3. 在 Unity Hub 中打开仓库根目录，等 Package Manager 完成依赖导入，然后打开 `Assets/Scenes/SampleScene.unity`。
4. 在 Viewer 中使用本机的游戏安装和下载目录。项目通过本地目录读取游戏资源。

## 构建 Windows 版

在仓库根目录运行以下命令，把 Unity 路径替换为本机安装路径。

```powershell
& 'D:\Unity\6000.0.16f1\Editor\Unity.exe' -batchmode -nographics -quit `
  -projectPath (Get-Location).Path `
  -executeMethod PrismViewerPlayerBuilder.BuildWindowsPlayerBatch `
  -prismOut (Join-Path (Get-Location).Path 'Builds\Windows') `
  -logFile (Join-Path (Get-Location).Path 'build.log')
```

## 本地依赖

恢复脚本从你已有的工程复制 Magica Cloth 2、着色器资源、本地生成的目录索引、MV 数据和辅助工具。这些依赖由本机提供。Unity 缓存、工作日志、抓帧、导出文件和归档的自定义部件留在工作工程中。

## 维护 Windows 发行包

当前工程的 `Assets/StreamingAssets/PrismTools` 需要包含 FFmpeg 7.1（libx264）、vgmstream CLI r2168 及其 DLL 和 StageMedia。发行包已经包含这些工具。开发时可用 Python 3.12 和 PowerShell 7 重新生成 StageMedia。

```powershell
python -m pip install WannaCRI==0.3.1 pyinstaller==6.21.0
pwsh -File .\tools\Build-StageMedia.ps1
```

舞台索引包含游戏资源地址、原始视频 SHA-256 和帧数。更新目录时先用 UnityPy 和 `tools/audit_stage_video_catalog.py` 取得对应游戏版本的舞台引用，再运行 `python tools/index_stage_media.py <audit.json>` 校验并更新映射。运行时只加载所选舞台需要的文件，原始素材保留在用户本机。

Unity 构建成功后用以下命令打包。压缩包保留工具和许可文件，排除游戏视频、原始着色器包和调试目录。

```powershell
pwsh -File .\tools\Package-Windows.ps1 -Build .\Builds\Windows -Archive .\Builds\PrismViewer-Windows.zip
```
