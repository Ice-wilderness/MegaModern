# FFmpeg 视频预览组件

本工具通过独立子进程调用 FFmpeg 生成截图，FFmpeg 不属于本项目自编源码。便携包内 `media/ffmpeg.exe` 来自本机已安装的 WinGet `Gyan.FFmpeg` 8.1 full build，未修改该二进制。版本为 `8.1-full_build-www.gyan.dev`，采用 GPL v3，完整许可证和构建信息随包提供。只分发截图必需的 ffmpeg，不包含 ffplay / ffprobe。

- [FFmpeg 官方下载入口](https://ffmpeg.org/download.html)链接到 Gyan 的 Windows 构建。
- [Gyan 构建与配置](https://www.gyan.dev/ffmpeg/builds/)
- [对应 FFmpeg 源码提交](https://github.com/FFmpeg/FFmpeg/commit/9047fa1b08)
- 二进制 SHA-256：`D1E2A156261ECC675081943197A85F08F2868784A0AF499171EDE89353EDAD31`

当前发布供用户本机个人使用。需要向第三方再分发时，应提供构建对应的完整源代码及所含依赖，遵循随包许可证；本项目未收集第三方依赖的完整可重建源代码归档，不把单个上游链接宣称为完整对应源码交付。

构建前运行 `tools/Prepare-Media.ps1`，默认寻找 PATH 中的已安装 FFmpeg；也可使用 `-FFmpegPath` 指定该构建的完整路径。脚本核对固定哈希并复制相邻的 LICENSE 与 README，不会自动下载或运行未知版本。`build.ps1` 自动执行这一准备过程。二进制保存在忽略提交的 artifacts，不提交到仓库。

预览仅通过随机路径的 127.0.0.1 HTTP 流读取解密片段。MEGA 分享密钥和远端直链不传给子进程；输入只允许限定的媒体容器和 HTTP/TCP 协议，禁用播放列表及本地文件输入。输出为内存中的 JPEG，不播放声音、不写出临时视频。48 MiB 是远端文件数据读取上限，不包含 HTTP / TLS 协议开销。
