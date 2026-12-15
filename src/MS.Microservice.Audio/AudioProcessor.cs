using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NAudio.Lame;
using NAudio.Dmo;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace MS.Microservice.Infrastructure.Common.NAudio
{
    /// <summary>
    /// 音频处理器实现
    /// </summary>
    public class AudioProcessor : IAudioProcessor
    {
        private readonly ILogger<AudioProcessor> _logger;

        public AudioProcessor() : this(NullLogger<AudioProcessor>.Instance)
        {
        }

        public AudioProcessor(ILogger<AudioProcessor> logger)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        private const int CopyBufferSize = 4096;
        internal const string CombineStagingExtension = ".audio-combine-tmp";
        internal static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        // Writers only read these private buffers; audio readers never use them.
        private static readonly byte[] SilenceBuffer = new byte[4096];
        private static readonly byte[] UnsignedPcm8SilenceBuffer = Enumerable.Repeat((byte)0x80, SilenceBuffer.Length).ToArray();

        /// <summary>
        /// 合并多个音频文件为一个文件
        /// </summary>
        public async ValueTask CombineAudioFilesAsync(IEnumerable<string> inputFiles, string outputFile, AudioCombineOptions? options = null)
        {
            options ??= new AudioCombineOptions();
            var files = inputFiles.ToArray();

            if (files.Length == 0)
            {
                throw new ArgumentException("输入文件列表不能为空", nameof(inputFiles));
            }

            ValidateInputFiles(files);
            var outputPath = Path.GetFullPath(outputFile);
            if (files.Any(file => PathComparer.Equals(Path.GetFullPath(file), outputPath)))
            {
                throw new ArgumentException("输出文件不能同时作为合并输入。", nameof(outputFile));
            }

            // 将文件路径转换为流源
            var streamSources = files.Select(file => new FileStreamSource(file, _logger)).ToArray();
            if (options.SortByFileName)
            {
                streamSources = streamSources.OrderBy(s => new FileInfo(s.SourcePath).Name).ToArray();
            }
            await CombineAudioSourcesAsync(streamSources, outputPath, options);
        }

        /// <summary>
        /// 合并多个音频流为一个文件
        /// </summary>
        public async ValueTask CombineAudioStreamsAsync(IEnumerable<Stream> inputStreams, string outputFile, AudioCombineOptions? options = null)
        {
            options ??= new AudioCombineOptions();
            var streams = inputStreams.ToArray();

            if (streams.Length == 0)
            {
                throw new ArgumentException("输入流列表不能为空", nameof(inputStreams));
            }

            // 将流转换为流源
            var streamSources = streams.Select(stream => new StreamSource(stream)).ToArray();

            await CombineAudioSourcesAsync(streamSources, outputFile, options);
        }

        /// <summary>
        /// 合并多个音频流并返回结果流
        /// </summary>
        public async ValueTask<Stream> CombineAudioStreamsAsync(IEnumerable<Stream> inputStreams, AudioFormat outputFormat, AudioCombineOptions? options = null)
        {
            options ??= new AudioCombineOptions();
            var streams = inputStreams.ToArray();

            if (streams.Length == 0)
            {
                throw new ArgumentException("输入流列表不能为空", nameof(inputStreams));
            }

            var outputStream = new MemoryStream();

            // 将流转换为流源
            var streamSources = streams.Select(stream => new StreamSource(stream)).ToArray();

            try
            {
                await CombineAudioSourcesAsync(streamSources, outputStream, outputFormat, options);
                outputStream.Position = 0;
                return outputStream;
            }
            catch
            {
                outputStream.Dispose();
                throw;
            }
            finally
            {
                foreach (var source in streamSources)
                {
                    source.Dispose();
                }
            }
        }

        /// <summary>
        /// 合并多个音频字节数组为一个文件
        /// </summary>
        public async ValueTask CombineAudioDataAsync(IEnumerable<byte[]> inputAudioData, string outputFile, AudioCombineOptions? options = null)
        {
            options ??= new AudioCombineOptions();
            var audioDataArray = inputAudioData.ToArray();

            if (audioDataArray.Length == 0)
            {
                throw new ArgumentException("输入音频数据列表不能为空", nameof(inputAudioData));
            }

            // 将字节数组转换为流源
            var streamSources = audioDataArray.Select(data => new StreamSource(new MemoryStream(data))).ToArray();

            await CombineAudioSourcesAsync(streamSources, outputFile, options);
        }

        /// <summary>
        /// 合并多个音频字节数组并返回结果字节数组
        /// </summary>
        public async ValueTask<byte[]> CombineAudioDataAsync(IEnumerable<byte[]> inputAudioData, AudioFormat outputFormat, AudioCombineOptions? options = null)
        {
            options ??= new AudioCombineOptions();
            var audioDataArray = inputAudioData.ToArray();

            if (audioDataArray.Length == 0)
            {
                throw new ArgumentException("输入音频数据列表不能为空", nameof(inputAudioData));
            }

            var outputStream = new MemoryStream();

            // 将字节数组转换为流源
            var streamSources = audioDataArray.Select(data => new StreamSource(new MemoryStream(data))).ToArray();

            try
            {
                await CombineAudioSourcesAsync(streamSources, outputStream, outputFormat, options);
                return outputStream.ToArray();
            }
            finally
            {
                outputStream.Dispose();
                foreach (var source in streamSources)
                {
                    source.Dispose();
                }
            }
        }

        /// <summary>
        /// 混音多个音频文件
        /// </summary>
        public async ValueTask MixAudioFilesAsync(IEnumerable<string> inputFiles, string outputFile, AudioMixOptions? options = null)
        {
            options ??= new AudioMixOptions();
            var files = inputFiles.ToArray();

            if (files.Length == 0)
            {
                throw new ArgumentException("输入文件列表不能为空", nameof(inputFiles));
            }

            ValidateInputFiles(files);
            EnsureOutputDirectory(outputFile);

            await Task.Run(() =>
            {
                var targetFormat = options.TargetFormat ?? new WaveFormat(44100, 16, 2);
                var outputFormat = GetOutputFormat(outputFile);

                var audioFileReaders = new List<AudioFileReader>(files.Length);
                try
                {
                    foreach (var file in files)
                    {
                        audioFileReaders.Add(new AudioFileReader(file));
                    }

                    var sampleProviders = audioFileReaders
                        .Select(reader => options.AutoConvertToStereo ? ConvertToStereo(reader) : reader.ToSampleProvider())
                        .ToList();

                    var mixer = new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(targetFormat.SampleRate, targetFormat.Channels));

                    foreach (var sampleProvider in sampleProviders)
                    {
                        mixer.AddMixerInput(sampleProvider);
                    }

                    WriteAudioToFile(mixer, outputFile, outputFormat, options);
                }
                finally
                {
                    audioFileReaders.ForEach(reader => reader.Dispose());
                }
            });
        }

        /// <summary>
        /// 转换音频格式
        /// </summary>
        public async ValueTask ConvertAudioFormatAsync(string inputFile, string outputFile, AudioConvertOptions options)
        {
            if (!File.Exists(inputFile))
            {
                throw new FileNotFoundException($"输入文件不存在: {inputFile}");
            }

            EnsureOutputDirectory(outputFile);

            await Task.Run(() =>
            {
                var inputFormat = GetInputFormat(inputFile);
                var outputFormat = GetOutputFormat(outputFile);

                using var reader = CreateAudioReader(inputFile, inputFormat);

                if (!reader.WaveFormat.Equals(options.TargetFormat))
                {
                    using var resampler = new MediaFoundationResampler(reader, options.TargetFormat)
                    {
                        ResamplerQuality = options.ResamplerQuality
                    };

                    WriteConvertedAudio(resampler, outputFile, outputFormat, options);
                }
                else
                {
                    WriteConvertedAudio(reader, outputFile, outputFormat, options);
                }
            });
        }

        /// <summary>
        /// 将单声道转换为立体声
        /// </summary>
        public async ValueTask ConvertMonoToStereoAsync(string inputFile, string outputFile, AudioConvertOptions? options = null)
        {
            options ??= new AudioConvertOptions();

            if (!File.Exists(inputFile))
            {
                throw new FileNotFoundException($"输入文件不存在: {inputFile}");
            }

            EnsureOutputDirectory(outputFile);

            await Task.Run(() =>
            {
                var outputFormat = GetOutputFormat(outputFile);
                using var reader = new AudioFileReader(inputFile);

                if (reader.WaveFormat.Channels == 2 && reader.WaveFormat.Equals(options.TargetFormat)
                    && CanCopyStereoInput(inputFile, outputFormat, options))
                {
                    File.Copy(inputFile, outputFile, true);
                    return;
                }

                var stereoProvider = ConvertToStereo(reader);
                if (stereoProvider.WaveFormat.SampleRate != options.TargetFormat.SampleRate)
                {
                    stereoProvider = new WdlResamplingSampleProvider(stereoProvider, options.TargetFormat.SampleRate);
                }

                switch (outputFormat)
                {
                    case AudioFormat.Mp3:
                        WriteSampleProviderToMp3(stereoProvider, outputFile, options.Mp3Preset);
                        break;
                    case AudioFormat.Wav:
                        WriteSampleProviderToWav(stereoProvider, outputFile);
                        break;
                    default:
                        throw new NotSupportedException($"不支持的输出格式: {outputFormat}");
                }
            });
        }

        #region Core Combine Methods (DRY Implementation)

        /// <summary>
        /// 核心合并方法 - 合并音频源到文件
        /// </summary>
        private async ValueTask CombineAudioSourcesAsync(IAudioSource[] sources, string outputFile, AudioCombineOptions options)
        {
            await Task.Run(() =>
            {
                string? ownedTemporaryPath = null;
                try
                {
                    try
                    {
                        outputFile = Path.GetFullPath(outputFile);
                        var outputFormat = GetOutputFormat(outputFile);
                        var targetFormat = options.TargetFormat ?? new WaveFormat(44100, 16, 2);
                        EnsureOutputDirectory(outputFile);
                        var temporaryPath = Path.Combine(Path.GetDirectoryName(outputFile)!, Guid.NewGuid().ToString("N") + CombineStagingExtension);
                        var fileOptions = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
                        if (!OperatingSystem.IsWindows() && File.Exists(outputFile))
                        {
                            fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                        }
                        using var output = new FileStream(temporaryPath, fileOptions);
                        ownedTemporaryPath = temporaryPath;
                        CombineAudioSources(sources, output, outputFormat, targetFormat, options);
                    }
                    finally
                    {
                        foreach (var source in sources)
                        {
                            source.Dispose();
                        }
                    }
                    if (File.Exists(outputFile))
                    {
                        if (!OperatingSystem.IsWindows())
                        {
                            File.SetUnixFileMode(ownedTemporaryPath, File.GetUnixFileMode(outputFile));
                        }
                        File.Replace(ownedTemporaryPath, outputFile, destinationBackupFileName: null);
                    }
                    else
                    {
                        File.Move(ownedTemporaryPath, outputFile);
                    }
                }
                catch (Exception failure) when (ownedTemporaryPath is not null)
                {
                    try
                    {
                        File.Delete(ownedTemporaryPath);
                    }
                    catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
                    {
                        throw new AggregateException("Audio combination and temporary file cleanup both failed.", failure, cleanup);
                    }
                    throw;
                }
            });
        }

        /// <summary>
        /// 核心合并方法 - 合并音频源到流
        /// </summary>
        private async ValueTask CombineAudioSourcesAsync(IAudioSource[] sources, Stream outputStream, AudioFormat outputFormat, AudioCombineOptions options)
        {
            await Task.Run(() =>
            {
                var targetFormat = options.TargetFormat ?? new WaveFormat(44100, 16, 2);
                CombineAudioSources(sources, outputStream, outputFormat, targetFormat, options);
            });
        }

        /// <summary>
        /// 核心合并逻辑 - 所有合并方法的基础实现
        /// </summary>
        private static void CombineAudioSources(IAudioSource[] sources, Stream output, AudioFormat outputFormat, WaveFormat targetFormat, AudioCombineOptions options)
        {
            switch (outputFormat)
            {
                case AudioFormat.Mp3:
                    CombineAudioSourcesAsMp3(sources, output, targetFormat, options);
                    break;
                case AudioFormat.Wav:
                    CombineAudioSourcesAsWav(sources, output, targetFormat, options);
                    break;
                default:
                    throw new NotSupportedException($"不支持的输出格式: {outputFormat}");
            }
        }

        /// <summary>
        /// 将音频源合并为MP3格式
        /// </summary>
        private static void CombineAudioSourcesAsMp3(IAudioSource[] sources, Stream output, WaveFormat targetFormat, AudioCombineOptions options)
        {
            using var mp3Writer = new LameMP3FileWriter(output, targetFormat, LAMEPreset.STANDARD);
            // 每段同步写完才处理下一段，整次合并可以反复填充同一个数组。
            var buffer = new byte[CopyBufferSize];

            foreach (var source in sources)
            {
                var reader = source.CreateReader();
                try
                {
                    using var resampler = new MediaFoundationResampler(reader, targetFormat)
                    {
                        ResamplerQuality = options.ResamplerQuality
                    };

                    CopyAudioData(resampler, mp3Writer, buffer);

                    if (options.SilenceDuration > 0)
                    {
                        WriteSilence(mp3Writer, targetFormat, options.SilenceDuration);
                    }
                }
                finally
                {
                    (reader as IDisposable)?.Dispose();
                }
            }
        }

        /// <summary>
        /// 将音频源合并为WAV格式
        /// </summary>
        private static void CombineAudioSourcesAsWav(IAudioSource[] sources, Stream output, WaveFormat targetFormat, AudioCombineOptions options)
        {
            var waveWriter = new WaveFileWriter(new NonClosingStreamWrapper(output), targetFormat);
            // Coalesce short segments before WaveFileWriter queries the file length on each write.
            using Stream destination = output is FileStream && sources.Length > 1
                ? new BufferedStream(waveWriter, CopyBufferSize)
                : waveWriter;
            var buffer = new byte[CopyBufferSize];

            foreach (var source in sources)
            {
                var reader = source.CreateReader();
                try
                {
                    if (!reader.WaveFormat.Equals(targetFormat))
                    {
                        using var resampler = new MediaFoundationResampler(reader, targetFormat)
                        {
                            ResamplerQuality = options.ResamplerQuality
                        };
                        CopyAudioData(resampler, destination, buffer);
                    }
                    else
                    {
                        CopyAudioData(reader, destination, buffer);
                    }

                    if (options.SilenceDuration > 0)
                    {
                        WriteSilence(destination, targetFormat, options.SilenceDuration);
                    }
                }
                finally
                {
                    (reader as IDisposable)?.Dispose();
                }
            }
        }

        #endregion

        #region Audio Source Abstractions

        /// <summary>
        /// 音频源接口
        /// </summary>
        private interface IAudioSource : IDisposable
        {
            string SourcePath
            {
                get;
            }
            IWaveProvider CreateReader();
        }

        /// <summary>
        /// 文件流音频源
        /// </summary>
        private class FileStreamSource : IAudioSource
        {
            public string SourcePath
            {
                get;
            }

            private readonly ILogger<AudioProcessor> _logger;

            public FileStreamSource(string filePath, ILogger<AudioProcessor> logger)
            {
                SourcePath = filePath;
                _logger = logger;
            }

            public IWaveProvider CreateReader()
            {
                return CreateAudioReader(SourcePath, _logger);
            }

            public void Dispose()
            {
                // 文件路径不需要显式释放
            }
        }

        /// <summary>
        /// 内存流音频源
        /// </summary>
        private class StreamSource : IAudioSource
        {
            private readonly Stream _stream;

            public string SourcePath => "<Stream>";

            public StreamSource(Stream stream)
            {
                _stream = stream;
            }

            public IWaveProvider CreateReader()
            {
                _stream.Position = 0;
                return CreateAudioReaderFromStream(_stream);
            }
            public void Dispose()
            {
                _stream?.Dispose();
            }
        }

        /// <summary>
        /// A stream wrapper that prevents the underlying stream from being closed/disposed
        /// when the wrapping writer (e.g. WaveFileWriter) is disposed.
        /// </summary>
        private sealed class NonClosingStreamWrapper(Stream inner) : Stream
        {
            public override bool CanRead => inner.CanRead;
            public override bool CanSeek => inner.CanSeek;
            public override bool CanWrite => inner.CanWrite;
            public override long Length => inner.Length;
            public override long Position
            {
                get => inner.Position; set => inner.Position = value;
            }
            public override void Flush() => inner.Flush();
            public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
            public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
            public override void SetLength(long value) => inner.SetLength(value);
            public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
            protected override void Dispose(bool disposing)
            { /* Do not dispose inner stream */
            }
        }

        #endregion

        #region Helper Methods

        /// <summary>
        /// 写入音频到文件 - 统一混音输出方法
        /// </summary>
        private static void WriteAudioToFile(ISampleProvider mixer, string outputFile, AudioFormat outputFormat, AudioMixOptions options)
        {
            switch (outputFormat)
            {
                case AudioFormat.Mp3:
                    WriteSampleProviderToMp3(mixer, outputFile, LAMEPreset.STANDARD);
                    break;
                case AudioFormat.Wav:
                    WriteSampleProviderToWav(mixer, outputFile, options.BufferSize);
                    break;
                default:
                    throw new NotSupportedException($"不支持的输出格式: {outputFormat}");
            }
        }

        #endregion

        #region Private Methods

        private static void ValidateInputFiles(string[] files)
        {
            foreach (var file in files)
            {
                if (!File.Exists(file))
                {
                    throw new FileNotFoundException($"输入文件不存在: {file}");
                }
            }
        }

        private static void EnsureOutputDirectory(string outputFile)
        {
            var directory = Path.GetDirectoryName(outputFile);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }
        }

        private static AudioFormat GetOutputFormat(string filePath)
        {
            var extension = Path.GetExtension(filePath).ToLowerInvariant();
            return extension switch
            {
                ".mp3" => AudioFormat.Mp3,
                ".wav" => AudioFormat.Wav,
                _ => throw new NotSupportedException($"不支持的文件格式: {extension}")
            };
        }

        private static AudioFormat GetInputFormat(string filePath)
        {
            var extension = Path.GetExtension(filePath).ToLowerInvariant();
            return extension switch
            {
                ".mp3" => AudioFormat.Mp3,
                ".wav" => AudioFormat.Wav,
                _ => AudioFormat.Auto
            };
        }

        private static WaveStream CreateAudioReader(string filePath, AudioFormat format)
        {
            return format switch
            {
                AudioFormat.Mp3 => new Mp3FileReader(filePath),
                AudioFormat.Wav => new WaveFileReader(filePath),
                AudioFormat.Auto => new AudioFileReader(filePath),
                _ => new AudioFileReader(filePath)
            };
        }

        private static IWaveProvider CreateAudioReader(string filePath, ILogger<AudioProcessor> logger)
        {
            try
            {
                var actualFormat = AudioFileFormatDetector.DetectActualFormat(filePath);
                var extensionFormat = GetInputFormat(filePath);
                // 如果格式不匹配,记录警告并使用实际格式
                if (actualFormat != extensionFormat && extensionFormat != AudioFormat.Auto)
                {
                    logger.LogWarning("Audio extension {Extension} does not match detected format {ActualFormat}",
                        Path.GetExtension(filePath), actualFormat);
                }
                return CreateAudioReader(filePath, actualFormat);
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("sample rate changes"))
            {
                // 尝试使用MediaFoundationReader作为备用
                try
                {
                    return new MediaFoundationReader(filePath);
                }
                catch (Exception mediaEx)
                {
                    throw new InvalidOperationException(
                        $"无法读取MP3文件 {filePath}。该文件可能包含不一致的采样率或已损坏。" +
                        $"原始错误: {ex.Message}. MediaFoundation备用方案也失败: {mediaEx.Message}", ex);
                }
            }
        }

        private static ISampleProvider ConvertToStereo(ISampleProvider input)
        {
            return input.WaveFormat.Channels == 2 ? input : new MonoToStereoSampleProvider(input);
        }

        private static void WriteConvertedAudio(IWaveProvider source, string outputFile, AudioFormat outputFormat, AudioConvertOptions options)
        {
            switch (outputFormat)
            {
                case AudioFormat.Mp3:
                    using (var mp3Writer = new LameMP3FileWriter(outputFile, options.TargetFormat, options.Mp3Preset))
                    {
                        CopyAudioData(source, mp3Writer);
                    }
                    break;
                case AudioFormat.Wav:
                    using (var waveWriter = new WaveFileWriter(outputFile, options.TargetFormat))
                    {
                        CopyAudioData(source, waveWriter);
                    }
                    break;
            }
        }

        private static void WriteSampleProviderToMp3(ISampleProvider sampleProvider, string outputFile, LAMEPreset preset)
        {
            var waveProvider = sampleProvider.ToWaveProvider();
            using var mp3Writer = new LameMP3FileWriter(outputFile, waveProvider.WaveFormat, preset);
            CopyAudioData(waveProvider, mp3Writer);
        }

        private static void WriteSampleProviderToWav(ISampleProvider sampleProvider, string outputFile, int samplesPerRead = 4096)
        {
            using var waveWriter = new WaveFileWriter(outputFile, sampleProvider.WaveFormat);
            // Preserve the array-length overflow for negative sample counts.
            var byteCount = checked((int)((uint)samplesPerRead * sizeof(float)));
            var bytes = ArrayPool<byte>.Shared.Rent(byteCount);
            try
            {
                // NAudio's WaveBuffer exposes both views over the same IEEE float samples.
                var samples = new WaveBuffer(bytes).FloatBuffer;
                int samplesRead;
                while ((samplesRead = sampleProvider.Read(samples, 0, samplesPerRead)) > 0)
                {
                    if (BitConverter.IsLittleEndian)
                    {
                        waveWriter.Write(bytes, 0, samplesRead * sizeof(float));
                    }
                    else
                    {
                        waveWriter.WriteSamples(samples, 0, samplesRead);
                    }
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(bytes, clearArray: true);
            }
        }

        private static void CopyAudioData(IWaveProvider source, Stream destination, byte[]? buffer = null)
        {
            // 合并时借用调用方的数组，单次转换省略参数时在这里分配一次。
            buffer ??= new byte[CopyBufferSize];
            int bytesRead;
            while ((bytesRead = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                destination.Write(buffer, 0, bytesRead);
            }
        }

        // Both output paths write PCM silence through their writer, including the MP3 encoder.
        internal static void WriteSilence(Stream output, WaveFormat format, float durationSeconds)
        {
            int bytesPerSample = format.BitsPerSample / 8;
            int samplesPerSecond = checked(format.SampleRate * format.Channels);
            // Keep the former float multiplication and sample truncation order.
            int totalSamples = checked((int)(samplesPerSecond * durationSeconds));
            int remaining = checked(totalSamples * bytesPerSample);
            ArgumentOutOfRangeException.ThrowIfNegative(remaining, nameof(durationSeconds));
            var buffer = format.BitsPerSample == 8 && IsPcm(format) ? UnsignedPcm8SilenceBuffer : SilenceBuffer;
            while (remaining > 0)
            {
                int count = Math.Min(remaining, buffer.Length);
                output.Write(buffer, 0, count);
                remaining -= count;
            }
        }

        private static bool IsPcm(WaveFormat format) => format switch
        {
            { Encoding: WaveFormatEncoding.Pcm } => true,
            WaveFormatExtensible extensible => extensible.SubFormat == AudioMediaSubtypes.MEDIASUBTYPE_PCM,
            // WaveFileReader exposes extensible headers as extra data: valid bits (2), channel mask (4), subtype GUID (16).
            WaveFormatExtraData { Encoding: WaveFormatEncoding.Extensible, ExtraSize: >= 22 } extra =>
                new Guid(extra.ExtraData.AsSpan(6, 16)) == AudioMediaSubtypes.MEDIASUBTYPE_PCM,
            _ => false
        };

        private static bool CanCopyStereoInput(string inputFile, AudioFormat outputFormat, AudioConvertOptions options)
        {
            if (AudioFileFormatDetector.GetFormatFromExtension(inputFile) != outputFormat)
            {
                return false;
            }

            if (outputFormat == AudioFormat.Wav)
            {
                // AudioFileReader 提供解码后的浮点格式，直拷前还需核对 WAV 头中的原始编码。
                using var wav = new WaveFileReader(inputFile);
                return wav.WaveFormat.Equals(options.TargetFormat);
            }
            return options.Mp3Preset == LAMEPreset.STANDARD
                && HasMatchingStereoMp3Frame(inputFile, options.TargetFormat.SampleRate);
        }

        private static bool HasMatchingStereoMp3Frame(string inputFile, int sampleRate)
        {
            using var input = File.OpenRead(inputFile);
            var header = new byte[10];
            if (input.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length)
            {
                return false;
            }

            long frameOffset = 0;
            if (header.AsSpan(0, 3).SequenceEqual("ID3"u8))
            {
                // ID3v2 用每字节的低七位记录标签长度，直接跳过封面等标签数据。
                if (header[3] is < 2 or > 4)
                {
                    return false;
                }

                int tagSize = 0;
                foreach (byte part in header.AsSpan(6, 4))
                {
                    if (part >= 0x80)
                    {
                        return false;
                    }

                    tagSize = (tagSize << 7) | part;
                }
                bool hasFooter = header[3] == 4 && (header[5] & 0x10) != 0;
                frameOffset = header.Length + tagSize + (hasFooter ? 10 : 0);
                input.Position = frameOffset;
                if (input.ReadAtLeast(header.AsSpan(0, 4), 4, throwOnEndOfStream: false) < 4)
                {
                    return false;
                }
            }

            // 只让帧解析器看指定位置的四个字节，避免在其他容器的内部搜索到同步字。
            using var frameHeader = new MemoryStream(header, 0, 4, writable: false);
            var frame = Mp3Frame.LoadFromStream(frameHeader, readData: false);
            return frame is { MpegLayer: MpegLayer.Layer3 } && frame.SampleRate == sampleRate
                && frame.ChannelMode != ChannelMode.Mono && frame.FrameLength <= input.Length - frameOffset;
        }

        private static IWaveProvider CreateAudioReaderFromStream(Stream stream)
        {
            try
            {
                // 检测流的格式
                var format = AudioFileFormatDetector.DetectFormatFromStream(stream);
                stream.Position = 0;

                return format switch
                {
                    AudioFormat.Mp3 => new Mp3FileReader(stream),
                    AudioFormat.Wav => new WaveFileReader(stream),
                    _ => new StreamAudioFileReader(stream)
                };
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("sample rate changes"))
            {
                // 对于有问题的MP3文件，尝试使用临时文件方案
                try
                {
                    return new StreamAudioFileReader(stream);
                }
                catch (Exception mediaEx)
                {
                    throw new InvalidOperationException(
                        $"无法读取音频流。该流可能包含不一致的采样率或已损坏。" +
                        $"原始错误: {ex.Message}. 备用方案也失败: {mediaEx.Message}", ex);
                }
            }
        }

        /// <summary>
        /// 支持从流读取的音频文件读取器包装器
        /// </summary>
        private class StreamAudioFileReader : IWaveProvider, IDisposable
        {
            private readonly string _tempFile;
            private readonly AudioFileReader _innerReader;
            private bool _disposed = false;

            public StreamAudioFileReader(Stream stream)
            {
                _tempFile = Path.GetTempFileName();
                try
                {
                    stream.Position = 0;
                    using (var fileStream = new FileStream(_tempFile, FileMode.Create, FileAccess.Write))
                    {
                        stream.CopyTo(fileStream);
                    }

                    _innerReader = new AudioFileReader(_tempFile);
                }
                catch
                {
                    CleanupTempFile();
                    throw;
                }
            }

            public WaveFormat WaveFormat => _innerReader.WaveFormat;

            public int Read(byte[] buffer, int offset, int count)
            {
                return _innerReader.Read(buffer, offset, count);
            }

            public void Dispose()
            {
                if (!_disposed)
                {
                    _innerReader?.Dispose();
                    CleanupTempFile();
                    _disposed = true;
                }
            }

            private void CleanupTempFile()
            {
                if (File.Exists(_tempFile))
                {
                    try
                    {
                        File.Delete(_tempFile);
                    }
                    catch { }
                }
            }
        }

        #endregion
    }
}
