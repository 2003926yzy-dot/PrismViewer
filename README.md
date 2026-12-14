# PrismViewer

PrismViewer 是一个 Unity 项目，提供角色与服装预览、舞台播放以及 FBX 和 Blender 导出。这个仓库保存 Windows 版 2026-12-14 的应用源码、Unity 工程配置和 Blender 脚本。

## 下载 Windows 版

在 [GitHub Releases](https://github.com/2003926yzy-dot/PrismViewer/releases) 下载 Windows x64 程序包。完整解压后双击 `PrismViewer.exe`。程序直接读取本机的游戏安装和缓存。播放器内的音频、舞台视频和录制需要将已有 PrismViewer 版本的本地媒体工具和数据补入新目录，具体命令见程序包内的说明。

## 在本地打开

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
