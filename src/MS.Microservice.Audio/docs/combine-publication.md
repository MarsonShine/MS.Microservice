# 目录合并重跑时，成品何时被替换

把 `combined.wav` 放在输入目录里，第一次按 `*.wav` 合并后，它也会匹配下一次的输入模式。旧实现先对目标路径创建写入器，再逐项打开输入。复现时，第二次读取 `combined.wav` 已经失败，而原先 192,046 字节的成品仅剩 46 字节文件头。

| 阶段 | 原实现 | 当前实现 |
| --- | --- | --- |
| 枚举输入 | `Directory.GetFiles` 接受所有匹配项 | 排除规范化后的输出路径和本组件正在写入的暂存文件 |
| 打开写入器 | 以最终路径创建 WAV 或 MP3 写入器 | 在目标目录以 `FileMode.CreateNew` 打开本次独占的文件流 |
| 读取、编码、关闭 | 直接改变目标文件，后续输入仍可能解码失败 | 只写暂存文件，结束编码并关闭输入后再发布 |
| 发布 | 读者可能看到部分内容 | 已有目标用 `File.Replace` 替换，首次生成用 `File.Move` 发布 |

下图中虚线表示已有成品。一次失败的编码没有走到替换步骤。

![输入文件写入暂存，成功时替换成品，失败时删除暂存](assets/combine-publication.svg)

## 为什么输入筛选和暂存都需要

只做暂存，旧成品还会参与第二次合并，重复运行会改变音频长度。只做输入筛选，后面的源文件损坏仍会留下部分输出。目录入口负责按路径筛选。显式文件列表若列出了输出路径，`CombineAudioFilesAsync` 在打开输出前抛出 `ArgumentException`。[目录入口](../AudioProcessorExtensions.cs) · [文件列表与发布实现](../AudioProcessor.cs)

文件、流和字节数组写到文件时共用发布逻辑。以下摘出写入和发布的关键调用，两段之间会关闭写入器、暂存流和接管的输入。

```csharp
using var output = new FileStream(temporaryPath, fileOptions);
ownedTemporaryPath = temporaryPath;
CombineAudioSources(sources, output, outputFormat, targetFormat, options);
```

```csharp
File.Replace(ownedTemporaryPath, outputFile, destinationBackupFileName: null);
```

`ownedTemporaryPath` 只在创建成功后赋值，失败清理只作用于本次创建的文件。回归用例用两个 WAV 得到 32 字节 PCM，再次合并后比较整个文件，并检查损坏的后续输入在有、无旧成品两种情况下的目录内容。[重跑与失败保护测试](../../../test/MS.Microservice.Audio.Tests/AudioResourceOwnershipTests.cs)
