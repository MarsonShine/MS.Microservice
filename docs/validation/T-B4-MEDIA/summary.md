# 延迟音轨的截取位置验收

基线 `481ce26430edb6848eb4493df38f718c35cd7b9f`。Windows、.NET SDK 11.0.100、Release，真实 FFmpeg 和 ffprobe 均为 7.1.1。测试从 `VideoProcessor.ExtractAudioAsync` 进入，解码成 PCM 后核对样本数、信号频率、采样率与声道。[处理代码与时间轴](../../../MS.Microservice.Media/docs/video-assets.md#从延迟开始的音轨截取片段)

四秒 MOV 含两条单声道音轨。第一条从容器 0 秒开始，第二条从 1 秒开始、长 2 秒。第二条配音在自身第 0.75 秒从 440 Hz 切至 880 Hz。下面两次请求均选择第二轨，采样率 48 kHz，截取时长 0.3 秒。

| 配音轨内起点 | 基线运行 | 修复后 |
| ---: | --- | --- |
| 0 秒 | FFmpeg 输出无可解码音频帧，发布前抛错 | 14,400 个样本，440 Hz（允许 ±5 Hz） |
| 1.1 秒 | 样本数正确，测得 439.99 Hz，期待 880 Hz | 14,400 个样本，880 Hz（允许 ±5 Hz） |

```powershell
$env:RUN_MEDIA_FFMPEG_TESTS = 'true'
dotnet test MS.Microservice.Media/test/MS.Microservice.Media.Tests/MS.Microservice.Media.Tests.csproj -c Release --filter FullyQualifiedName~ExtractTrimsRelativeToTheSelectedAudioTracksFirstSample
dotnet test MS.Microservice.Media/MS.Microservice.Media.slnx -c Release
```

定向用例在基线 2 项失败，修复后 2 项通过。完整解决方案中，Media 256 项通过、0 跳过，Inference 136 项通过、64 项跳过，总计 392 项通过、0 失败。跳过项需要单独配置的模型或 Python 推理环境。本次实际运行了音视频编辑、拼接、截帧、水印和音轨提取的 FFmpeg 测试。

未剪辑的整轨提取保留原参数。以相同源转 M4A 的对照表明，无条件归零会将封装起点从 0.978 秒改成 0 秒（含 AAC 编码延迟），因此只在指定起点或时长时使用 `asetpts`。已渲染并核对技术文档的双时间线、频率、区间与相对链接。
