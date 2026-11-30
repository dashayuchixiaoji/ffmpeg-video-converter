# ffmpeg-video-converter

Windows 桌面端绿色视频批量转换工具（C# WinForms + 内置 ffmpeg）。双击 `VideoConverter.exe` 即可运行，免安装、免配置运行时（依赖系统自带的 .NET Framework 4.x）。

## 功能

- 单文件多选、整个目录批量导入（可递归包含子目录）
- 队列列表：状态 / 文件名 / 源路径 / 目标路径 / 进度 / 加速方式
- 开始、暂停（挂起 ffmpeg 进程）、继续、停止
- 三种源文件处理方式：
  - **保留源文件**：输出到指定输出目录，源文件不动
  - **转换后删除源文件**：成功转码后删除源文件
  - **替换源文件**：输出写回源目录；同容器先写临时文件再覆盖，输出目录不可编辑
- 转换成功后只做文件头轻量检查（存在、非空、含视频流），不解码整文件，不增加翻倍耗时；任务完成进度固定显示 100%
- 目录批量导入时，输出目录保留输入的相对子目录结构；单选文件平铺到输出根目录
- 加速策略（自动探测源编码后决策）：
  - 容器与编码都一致 → **跳过**
  - 音视频编码都匹配 → **纯重封装**，`-c copy`，不重新编码
  - 视频匹配、音频不同 → **仅转音频**，`-c:v copy`，视频流直接复制
  - 否则 → **完整转码**

## 目录结构

```
ffmpeg-video-converter/
├── src/ConverterApp.cs      # 全部源码（单文件，C# 5 兼容写法）
├── build/compile.ps1        # 编译脚本
├── build/package.ps1        # 打包绿色 zip
├── release/VideoConverter/  # 解压即用的绿色目录（exe + ffmpeg.exe + README）
├── README.md
└── .gitignore
```

## 内置预设

| 预设 | 容器 | 视频编码 | 音频编码 |
| --- | --- | --- | --- |
| MP4 · H.264 + AAC | mp4 | libx264 | aac |
| TS · H.264 + AAC | ts | libx264 | aac |
| WebM · VP9 + Opus | webm | libvpx-vp9 | libopus |
| WebM · AV1 + Opus | webm | libaom-av1 | libopus |
| MKV · HEVC + AAC | mkv | libx265 | aac |
| AVI · MPEG-4 + MP3 | avi | mpeg4 | libmp3lame |
| MOV · ProRes + PCM | mov | prores_ks | pcm_s16le |

## 本地编译

需要 Windows 自带的 .NET Framework 4.x 编译器（`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`），无需 Visual Studio：

```powershell
.\build\compile.ps1
```

编译产物在 `release\VideoConverter\`，脚本会自动把项目根目录旁的 `ffmpeg.exe` 复制进去。

## 打包发布

```powershell
.\build\package.ps1
```

生成 `dist\VideoConverter-green.zip`，解压后双击 `VideoConverter.exe` 使用。

### GitHub 发布注意事项

- `ffmpeg.exe` 约 **105 MB**，超过 GitHub 仓库单文件 100 MB 限制，**不要把它提交进 Git 仓库**；`.gitignore` 已忽略 `release/**/*.exe`。
- 仓库只提交源码、脚本和 README；绿色包（含 ffmpeg.exe）通过 **GitHub Release 的 zip 附件**分发，或使用 Git LFS 单独管理 ffmpeg.exe。
- 目标机器需为 Windows 10/11（.NET Framework 4.x 系统自带）。

## 无头自测（开发验证用）

```powershell
VideoConverter.exe --selftest <源视频> <预设名或序号> <输出文件>
VideoConverter.exe --formtest      # 实例化界面、捕获启动异常
```
