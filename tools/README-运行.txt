PrismViewer Windows x64

完整解压，在解压目录中双击 PrismViewer.exe。请保留同级的 PrismViewer_Data、MonoBleedingEdge、D3D12 和 DLL 文件。

本版需要 Windows 版 SONG for PRISM 和游戏已下载的对应资源。请先在当前 Windows 账户启动游戏并完成资源下载。程序读取 DMM Game Player 的安装记录和本机游戏缓存，不修改游戏文件。未下载的歌曲或服装需要先在游戏内下载。

选择角色和已支持的 MV 后，程序自动读取歌曲音轨，首次播放会按需处理舞台屏幕视频，准备完毕自动开始。录制工具已内置，无需安装 Python、FFmpeg、Unity 或旧版 PrismViewer。Blender 工程导出仍需要单独的 Blender。

台屏缓存位置为 %USERPROFILE%\AppData\LocalLow\DefaultCompany\PrismViewer\StageVideo\v1
退出程序后可以删除该目录释放空间，下次播放会重新生成。

需要手动指定非标准位置时，可用以下启动参数
-prismGameRoot "D:\DMMGAMES\SONGforPRISM"
-prismBundleRoot "D:\path\to\imasscprism\D"

音视频工具与许可文件位于 PrismViewer_Data\StreamingAssets\PrismTools
FFmpeg 7.1  https://github.com/FFmpeg/FFmpeg/tree/n7.1
vgmstream r2168  https://github.com/vgmstream/vgmstream
WannaCRI 0.3.1  https://github.com/donmai-me/WannaCRI
