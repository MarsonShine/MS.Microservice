# 截图与音轨提取的验收边界

调用和格式见 [Media README](../README.md)。两个入口复用视频探测、进程管理和暂存发布；普通音频编辑仍由 Audio 组件承担。

## 截图

时间须落在已知容器时长的 `[0, duration)`，但容器可能比视频轨更长，所以检查通过仍可能无帧。FFmpeg 精确寻址选不早于请求时刻的第一帧；末尾没有后续帧时返回读取错误，不根据平均帧率猜测或向前夹取。

先校验方向校正后的画面与图片预算，再让 FFmpeg 写无损 PNG，交 `ImageProcessor` 裁剪、缩放和编码到目标格式。这样 JPEG 只发生最后一次有损编码。显式图片选项的格式必须与目标扩展名相同。

中间 PNG 解码也受压缩字节预算约束，高噪声大图可能在像素预算内却超过该限额。检查并不硬限制 FFmpeg 的全部 native 内存或磁盘写量；错误时只删除本次暂存文件。

## 音轨

`AudioTrackIndex` 是音频集合中的零基索引，不是容器绝对 stream index。先探测所选轨的采样率、声道和可用时长，编码命令显式指定该采样率／声道，输出再探测核对，避免隐式重采样或混音。

WAV 输出 PCM16，MP3／M4A 请求 192 kbps，FLAC 用无损编码；MP3 只支持单／双声道。保持采样率不等于所有编码器都接受该采样率，缺失编码器或不支持参数会按进程失败处理。

时间起点与结束检查优先所选音轨时长，未知时回退容器时长；超过余下部分的 Duration 自然截到尾部。输出使用 ffprobe 解码计数，必须存在可解码帧才发布，这会额外读取输出。返回实际编码、采样率、声道和可得到的时长，不能把有损编码时长当作逐样本精度证明。

无音轨、轨道不存在和纯音频输入均失败；该入口先要求视频轨，不能用它代替一般音频转换。

### 从延迟开始的音轨截取片段

`AudioExtractionOptions.Start` 从所选音轨的第一个解码样本起算。以一段四秒的视频为例，原声从容器 0 秒开始，配音从 1 秒开始、长 2 秒。假设配音前 0.75 秒是 440 Hz，此后是 880 Hz。调用 `ExtractAudioAsync` 选 `AudioTrackIndex = 1`、`Start = 1.1s`、`Duration = 0.3s`，应取到配音的 880 Hz 段。

![容器和配音轨用不同的时间零点，旧截点在 440 Hz 段，按轨内位置换算的截点在 880 Hz 段。](assets/selected-audio-trim-timeline.svg)

图中两个区间都是 0.3 秒，转换为 48 kHz 单声道 WAV 后都能得到 14,400 个样本。只核对输出时长或样本数会漏掉剪错位置的问题。[实际频率与样本数回归](../test/MS.Microservice.Media.Tests/Video/VideoAssetsTests.cs)

旧命令把输出选项 `-ss` 应用于仍带容器偏移的音频时间戳。在此例中，容器 1.1–1.4 秒对应配音自身的 0.1–0.4 秒。只给 `Duration = 0.3s` 时，容器的前 0.3 秒还没有这条配音的样本，解码计数校验会拒绝发布。现在只在请求截片时给已选音轨加一道时间戳过滤。下面列出同一输入对应的输出参数。[FFmpeg 起止时间选项](https://ffmpeg.org/ffmpeg.html#Main-options)

```diff
- -ss 1.1 -t 0.3 -map 0:a:1
+ -af asetpts=PTS-STARTPTS -ss 1.1 -t 0.3 -map 0:a:1
```

`PTS` 是当前音频帧的显示时间戳，`STARTPTS` 是首个输入帧的时间戳。减掉这一常量后，首帧落在轨内 0 秒，各帧之间的时间差保持原样。这样选轨、时长校验和剪辑共用同一时间起点。整轨提取（`Start = 0`、`Duration = null`）仍沿用编码器和封装器处理原始时间戳的方式。[提取代码](../src/MS.Microservice.Media/Video/VideoProcessor.Assets.cs) · [FFmpeg setpts / asetpts](https://ffmpeg.org/ffmpeg-filters.html#setpts_002c-asetpts)

## 生命周期与回归

两个路径都先生成独占暂存文件，完整处理和验收后才不覆盖地发布。父目录可按需创建，失败不递归删除它；进程、取消、超时、诊断和聚合清理异常遵循[共享视频生命周期](video.md)。

[VideoAssetsTests](../test/MS.Microservice.Media.Tests/Video/VideoAssetsTests.cs) 检查实际截图像素、所选音轨、编码／采样率／声道、空帧和时间边界、错误格式、取消及目标保护。真实测试需 `RUN_MEDIA_FFMPEG_TESTS=true`，并提供 PNG/JPEG/WebP、PCM、MP3、AAC、FLAC 及 fixture 用 FFV1 编解码支持。
