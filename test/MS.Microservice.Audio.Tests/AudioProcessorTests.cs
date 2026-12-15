using Microsoft.Extensions.Logging;
using NSubstitute;
using MS.Microservice.Infrastructure.Common.NAudio;
using NAudio.Wave;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace MS.Microservice.Infrastructure.Tests.Common.NAudio
{
    public class AudioProcessorTests : IDisposable
    {
        private readonly string _testDataDirectory;
        private readonly string _outputDirectory;
        private readonly IAudioProcessor _audioProcessor;
        private readonly List<string> _createdFiles;

        public AudioProcessorTests()
        {
            _testDataDirectory = Path.Combine(Path.GetTempPath(), "AudioProcessorTests", Guid.NewGuid().ToString());
            _outputDirectory = Path.Combine(_testDataDirectory, "Output");
            _audioProcessor = new AudioProcessor();
            _createdFiles = new List<string>();

            // 创建测试目录
            Directory.CreateDirectory(_testDataDirectory);
            Directory.CreateDirectory(_outputDirectory);

            // 创建测试音频文件
            CreateTestAudioFiles();
        }

        public void Dispose()
        {
            // 清理测试文件和目录
            try
            {
                if (Directory.Exists(_testDataDirectory))
                {
                    Directory.Delete(_testDataDirectory, true);
                }
            }
            catch
            {
                // 忽略清理错误
            }
        }

        #region 测试文件创建

        private void CreateTestAudioFiles()
        {
            // 创建测试用的WAV文件
            CreateTestWavFile("test1.wav", 2.0, 44100, 16, 1); // 2秒，单声道
            CreateTestWavFile("test2.wav", 1.5, 44100, 16, 2); // 1.5秒，立体声
            CreateTestWavFile("test3.wav", 3.0, 22050, 16, 1); // 3秒，单声道，低采样率
            CreateTestWavFile("mono.wav", 1.0, 44100, 16, 1);  // 单声道测试文件
            CreateTestWavFile("stereo.wav", 1.0, 44100, 16, 2); // 立体声测试文件
        }

        private void CreateTestWavFile(string filename, double durationSeconds, int sampleRate, int bitsPerSample, int channels)
        {
            var filePath = Path.Combine(_testDataDirectory, filename);
            var waveFormat = new WaveFormat(sampleRate, bitsPerSample, channels);

            using var writer = new WaveFileWriter(filePath, waveFormat);

            // 生成简单的正弦波音频数据
            var samplesPerSecond = sampleRate * channels;
            var totalSamples = (int)(samplesPerSecond * durationSeconds);
            var amplitude = 0.25; // 降低音量避免过载
            var frequency = 440.0; // A4音符

            var buffer = new byte[totalSamples * (bitsPerSample / 8)];

            for (int i = 0; i < totalSamples; i++)
            {
                var sampleIndex = i / channels;
                var time = (double)sampleIndex / sampleRate;
                var sampleValue = (short)(amplitude * short.MaxValue * Math.Sin(2 * Math.PI * frequency * time));

                var bytes = BitConverter.GetBytes(sampleValue);
                var byteIndex = i * (bitsPerSample / 8);

                if (byteIndex + 1 < buffer.Length)
                {
                    buffer[byteIndex] = bytes[0];
                    buffer[byteIndex + 1] = bytes[1];
                }
            }

            writer.Write(buffer, 0, buffer.Length);
            _createdFiles.Add(filePath);
        }

        #endregion



        #region CombineAudioFilesAsync 测试

        [Fact]
        public async Task MismatchedExtensionLogsThroughHostAndUsesDetectedAudio()
        {
            var logger = Substitute.For<ILogger<AudioProcessor>>();
            var mislabeled = Path.Combine(_testDataDirectory, "mislabeled.mp3");
            File.Copy(Path.Combine(_testDataDirectory, "test1.wav"), mislabeled);
            var output = Path.Combine(_outputDirectory, "detected.wav");

            await new AudioProcessor(logger).CombineAudioFilesAsync([mislabeled], output);

            using var reader = new WaveFileReader(output);
            Assert.True(reader.Length > 0);
            var entry = Assert.Single(logger.ReceivedCalls(), call => call.GetMethodInfo().Name == nameof(ILogger.Log));
            var arguments = entry.GetArguments();
            Assert.Equal(LogLevel.Warning, arguments[0]);
            Assert.Contains(".mp3", arguments[2]!.ToString());
            Assert.DoesNotContain(mislabeled, arguments[2]!.ToString());
        }

        [Fact]
        public async Task CombineAudioFilesAsync_WithValidWavFiles_ShouldCreateCombinedFile()
        {
            // Arrange
            var inputFiles = new[]
            {
                Path.Combine(_testDataDirectory, "test1.wav"),
                Path.Combine(_testDataDirectory, "test2.wav")
            };
            var outputFile = Path.Combine(_outputDirectory, "combined.wav");
            var options = new AudioCombineOptions
            {
                TargetFormat = new WaveFormat(44100, 16, 2),
                SilenceDuration = 0.5f,
                SortByFileName = true,
                ResamplerQuality = 60
            };

            // Act
            await _audioProcessor.CombineAudioFilesAsync(inputFiles, outputFile, options);

            // Assert
            Assert.True(File.Exists(outputFile));

            // 验证输出文件的属性
            using var reader = new WaveFileReader(outputFile);
            Assert.Equal(44100, reader.WaveFormat.SampleRate);
            Assert.Equal(2, reader.WaveFormat.Channels);
            Assert.True(reader.TotalTime.TotalSeconds > 3.0); // 应该大于原始文件时长之和
        }

        [Fact]
        public async Task CombineAudioFilesAsync_WithEmptyInputFiles_ShouldThrowArgumentException()
        {
            // Arrange
            var emptyInputFiles = Array.Empty<string>();
            var outputFile = Path.Combine(_outputDirectory, "empty.wav");

            // Act & Assert
            var exception = await Assert.ThrowsAsync<ArgumentException>(
                async () => await _audioProcessor.CombineAudioFilesAsync(emptyInputFiles, outputFile));

            Assert.Equal("inputFiles", exception.ParamName);
        }

        [Fact]
        public async Task CombineAudioFilesAsync_WithNonExistentFile_ShouldThrowFileNotFoundException()
        {
            // Arrange
            var inputFiles = new[]
            {
                Path.Combine(_testDataDirectory, "test1.wav"),
                Path.Combine(_testDataDirectory, "nonexistent.wav")
            };
            var outputFile = Path.Combine(_outputDirectory, "combined.wav");

            // Act & Assert
            await Assert.ThrowsAsync<FileNotFoundException>(
                async () => await _audioProcessor.CombineAudioFilesAsync(inputFiles, outputFile));
        }

        [Fact]
        public async Task CombineAudioFilesAsync_WithNullOptions_ShouldUseDefaultOptions()
        {
            // Arrange
            var inputFiles = new[]
            {
                Path.Combine(_testDataDirectory, "test1.wav")
            };
            var outputFile = Path.Combine(_outputDirectory, "combined_default.wav");

            // Act
            await _audioProcessor.CombineAudioFilesAsync(inputFiles, outputFile, null);

            // Assert
            Assert.True(File.Exists(outputFile));
        }

        #endregion

        #region MixAudioFilesAsync 测试

        [Fact]
        public async Task MixAudioFilesAsync_WithValidWavFiles_ShouldCreateMixedFile()
        {
            // Arrange
            var inputFiles = new[]
            {
                Path.Combine(_testDataDirectory, "test1.wav"),
                Path.Combine(_testDataDirectory, "test2.wav")
            };
            var outputFile = Path.Combine(_outputDirectory, "mixed.wav");
            var options = new AudioMixOptions
            {
                TargetFormat = new WaveFormat(44100, 16, 2),
                AutoConvertToStereo = true,
                BufferSize = 4096
            };

            // Act
            await _audioProcessor.MixAudioFilesAsync(inputFiles, outputFile, options);

            // Assert
            Assert.True(File.Exists(outputFile));

            // 验证输出文件的属性
            using var reader = new WaveFileReader(outputFile);
            Assert.Equal(44100, reader.WaveFormat.SampleRate);
            Assert.Equal(2, reader.WaveFormat.Channels);
        }

        [Fact]
        public async Task MixAudioFilesAsync_WritesExactFloatSamplesThroughPartialLastBlock()
        {
            var format = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2);
            var first = Path.Combine(_testDataDirectory, "left-right.wav");
            var second = Path.Combine(_testDataDirectory, "shorter.wav");
            using (var writer = new WaveFileWriter(first, format))
            {
                writer.WriteSamples([0.75f, -0.5f, 0.25f, -0.125f, -0.25f, 0.5f], 0, 6);
            }

            using (var writer = new WaveFileWriter(second, format))
            {
                writer.WriteSamples([0.75f, -0.75f], 0, 2);
            }

            var output = Path.Combine(_outputDirectory, "exact-mix.wav");
            await _audioProcessor.MixAudioFilesAsync([first, second], output,
                new AudioMixOptions { TargetFormat = format, BufferSize = 4 });

            using var reader = new WaveFileReader(output);
            Assert.Equal(format, reader.WaveFormat);
            float[] expected = [1.5f, -1.25f, 0.25f, -0.125f, -0.25f, 0.5f];
            Assert.Equal(expected.Length * sizeof(float), reader.Length);
            var actual = new float[expected.Length];
            Assert.Equal(actual.Length, reader.ToSampleProvider().Read(actual, 0, actual.Length));
            Assert.Equal(expected, actual);
        }

        [Fact]
        public async Task MixAudioFilesAsync_WithEmptyInputFiles_ShouldThrowArgumentException()
        {
            // Arrange
            var emptyInputFiles = Array.Empty<string>();
            var outputFile = Path.Combine(_outputDirectory, "mixed_empty.wav");

            // Act & Assert
            var exception = await Assert.ThrowsAsync<ArgumentException>(
                async () => await _audioProcessor.MixAudioFilesAsync(emptyInputFiles, outputFile));

            Assert.Equal("inputFiles", exception.ParamName);
        }

        [Fact]
        public async Task MixAudioFilesAsync_WithNullOptions_ShouldUseDefaultOptions()
        {
            // Arrange
            var inputFiles = new[]
            {
                Path.Combine(_testDataDirectory, "test1.wav"),
                Path.Combine(_testDataDirectory, "test2.wav")
            };
            var outputFile = Path.Combine(_outputDirectory, "mixed_default.wav");

            // Act
            await _audioProcessor.MixAudioFilesAsync(inputFiles, outputFile, null);

            // Assert
            Assert.True(File.Exists(outputFile));
        }

        #endregion

        #region ConvertAudioFormatAsync 测试

        [Fact]
        public async Task ConvertAudioFormatAsync_WavToWav_WithDifferentFormat_ShouldConvert()
        {
            // Arrange
            var inputFile = Path.Combine(_testDataDirectory, "test3.wav"); // 22050Hz
            var outputFile = Path.Combine(_outputDirectory, "converted.wav");
            var options = new AudioConvertOptions
            {
                TargetFormat = new WaveFormat(44100, 16, 2), // 转换为44100Hz立体声
                ResamplerQuality = 60
            };

            // Act
            await _audioProcessor.ConvertAudioFormatAsync(inputFile, outputFile, options);

            // Assert
            Assert.True(File.Exists(outputFile));

            using var reader = new WaveFileReader(outputFile);
            Assert.Equal(44100, reader.WaveFormat.SampleRate);
            Assert.Equal(2, reader.WaveFormat.Channels);
        }

        [Fact]
        public async Task ConvertAudioFormatAsync_WithNonExistentFile_ShouldThrowFileNotFoundException()
        {
            // Arrange
            var inputFile = Path.Combine(_testDataDirectory, "nonexistent.wav");
            var outputFile = Path.Combine(_outputDirectory, "converted.wav");
            var options = new AudioConvertOptions();

            // Act & Assert
            await Assert.ThrowsAsync<FileNotFoundException>(
                async () => await _audioProcessor.ConvertAudioFormatAsync(inputFile, outputFile, options));
        }

        [Fact]
        public async Task ConvertAudioFormatAsync_SameFormat_ShouldStillProcess()
        {
            // Arrange
            var inputFile = Path.Combine(_testDataDirectory, "test2.wav"); // 44100Hz立体声
            var outputFile = Path.Combine(_outputDirectory, "converted_same.wav");
            var options = new AudioConvertOptions
            {
                TargetFormat = new WaveFormat(44100, 16, 2) // 相同格式
            };

            // Act
            await _audioProcessor.ConvertAudioFormatAsync(inputFile, outputFile, options);

            // Assert
            Assert.True(File.Exists(outputFile));
        }

        #endregion

        #region ConvertMonoToStereoAsync 测试

        [Fact]
        public async Task ConvertMonoToStereoAsync_WithMonoFile_ShouldCreateStereoFile()
        {
            // Arrange
            var inputFile = Path.Combine(_testDataDirectory, "mono.wav");
            var outputFile = Path.Combine(_outputDirectory, "mono_to_stereo.wav");
            var options = new AudioConvertOptions
            {
                TargetFormat = new WaveFormat(44100, 16, 2)
            };

            // Act
            await _audioProcessor.ConvertMonoToStereoAsync(inputFile, outputFile, options);

            // Assert
            Assert.True(File.Exists(outputFile));

            using var reader = new WaveFileReader(outputFile);
            Assert.Equal(2, reader.WaveFormat.Channels); // 应该转换为立体声
        }

        [Fact]
        public async Task ConvertMonoToStereoAsync_WithStereoFile_ShouldHandleCorrectly()
        {
            // Arrange
            var inputFile = Path.Combine(_testDataDirectory, "stereo.wav");
            var outputFile = Path.Combine(_outputDirectory, "stereo_to_stereo.wav");
            var options = new AudioConvertOptions
            {
                TargetFormat = new WaveFormat(44100, 16, 2)
            };

            // Act
            await _audioProcessor.ConvertMonoToStereoAsync(inputFile, outputFile, options);

            // Assert
            Assert.True(File.Exists(outputFile));

            using var reader = new WaveFileReader(outputFile);
            Assert.Equal(2, reader.WaveFormat.Channels);
        }

        [Fact]
        public async Task ConvertMonoToStereoAsync_WithNullOptions_ShouldUseDefaultOptions()
        {
            // Arrange
            var inputFile = Path.Combine(_testDataDirectory, "mono.wav");
            var outputFile = Path.Combine(_outputDirectory, "mono_to_stereo_default.wav");

            // Act
            await _audioProcessor.ConvertMonoToStereoAsync(inputFile, outputFile, null);

            // Assert
            Assert.True(File.Exists(outputFile));
        }

        [Fact]
        public async Task ConvertMonoToStereoAsync_WithNonExistentFile_ShouldThrowFileNotFoundException()
        {
            // Arrange
            var inputFile = Path.Combine(_testDataDirectory, "nonexistent.wav");
            var outputFile = Path.Combine(_outputDirectory, "output.wav");

            // Act & Assert
            await Assert.ThrowsAsync<FileNotFoundException>(
                async () => await _audioProcessor.ConvertMonoToStereoAsync(inputFile, outputFile));
        }

        #endregion

        #region 扩展方法测试

        [Fact]
        public async Task CombineDirectoryAudioFilesAsync_WithValidDirectory_ShouldCombineAllFiles()
        {
            // Arrange
            var outputFile = Path.Combine(_outputDirectory, "directory_combined.wav");
            var options = new AudioCombineOptions
            {
                TargetFormat = new WaveFormat(44100, 16, 2),
                SilenceDuration = 0.2f
            };

            // Act
            await _audioProcessor.CombineDirectoryAudioFilesAsync(
                _testDataDirectory, outputFile, "*.wav", options);

            // Assert
            Assert.True(File.Exists(outputFile));

            using var reader = new WaveFileReader(outputFile);
            Assert.True(reader.TotalTime.TotalSeconds > 5.0); // 应该包含多个文件的总时长
        }

        [Fact]
        public async Task CombineDirectoryAudioFilesAsync_WithNonExistentDirectory_ShouldThrowDirectoryNotFoundException()
        {
            // Arrange
            var nonExistentDirectory = Path.Combine(_testDataDirectory, "nonexistent");
            var outputFile = Path.Combine(_outputDirectory, "output.wav");

            // Act & Assert
            await Assert.ThrowsAsync<DirectoryNotFoundException>(
                async () => await _audioProcessor.CombineDirectoryAudioFilesAsync(nonExistentDirectory, outputFile));
        }

        [Fact]
        public void GetAudioFileInfo_WithValidFile_ShouldReturnCorrectInfo()
        {
            // Arrange
            var inputFile = Path.Combine(_testDataDirectory, "test1.wav");

            // Act
            var audioInfo = AudioProcessorExtensions.GetAudioFileInfo(inputFile);

            // Assert
            Assert.NotNull(audioInfo);
            Assert.Equal(inputFile, audioInfo.FilePath);
            Assert.Equal(44100, audioInfo.SampleRate);
            Assert.Equal(1, audioInfo.Channels);
            Assert.Equal(16, audioInfo.BitsPerSample);
            Assert.True(audioInfo.Duration.TotalSeconds > 1.8); // 约2秒
            Assert.True(audioInfo.FileSize > 0);
        }

        [Fact]
        public void GetAudioFileInfo_WithNonExistentFile_ShouldThrowFileNotFoundException()
        {
            // Arrange
            var nonExistentFile = Path.Combine(_testDataDirectory, "nonexistent.wav");

            // Act & Assert
            Assert.Throws<FileNotFoundException>(
                () => AudioProcessorExtensions.GetAudioFileInfo(nonExistentFile));
        }

        #endregion

        #region CombineAudioStreamsAsync 测试

        [Fact]
        public async Task CombineAudioStreamsAsync_WithValidStreamsToFile_ShouldCreateCombinedFile()
        {
            // Arrange
            var inputStreams = new List<Stream>();
            try
            {
                // 创建音频流
                inputStreams.Add(new FileStream(Path.Combine(_testDataDirectory, "test1.wav"), FileMode.Open, FileAccess.Read));
                inputStreams.Add(new FileStream(Path.Combine(_testDataDirectory, "test2.wav"), FileMode.Open, FileAccess.Read));

                var outputFile = Path.Combine(_outputDirectory, "streams_combined.wav");
                var options = new AudioCombineOptions
                {
                    TargetFormat = new WaveFormat(44100, 16, 2),
                    SilenceDuration = 0.3f,
                    ResamplerQuality = 60
                };

                // Act
                await _audioProcessor.CombineAudioStreamsAsync(inputStreams, outputFile, options);

                // Assert
                Assert.True(File.Exists(outputFile));

                using var reader = new WaveFileReader(outputFile);
                Assert.Equal(44100, reader.WaveFormat.SampleRate);
                Assert.Equal(2, reader.WaveFormat.Channels);
                Assert.True(reader.TotalTime.TotalSeconds > 3.0); // 应该大于原始文件时长之和
            }
            finally
            {
                foreach (var stream in inputStreams)
                {
                    stream?.Dispose();
                }
            }
        }

        [Fact]
        public async Task CombineAudioStreamsAsync_WithValidStreamsToStream_ShouldReturnCombinedStream()
        {
            // Arrange
            var inputStreams = new List<Stream>();
            try
            {
                // 创建音频流
                inputStreams.Add(new FileStream(Path.Combine(_testDataDirectory, "test1.wav"), FileMode.Open, FileAccess.Read));
                inputStreams.Add(new FileStream(Path.Combine(_testDataDirectory, "test2.wav"), FileMode.Open, FileAccess.Read));

                var outputFormat = AudioFormat.Wav;
                var options = new AudioCombineOptions
                {
                    TargetFormat = new WaveFormat(44100, 16, 2),
                    SilenceDuration = 0.2f
                };

                // Act
                var resultStream = await _audioProcessor.CombineAudioStreamsAsync(inputStreams, outputFormat, options);

                // Assert
                Assert.NotNull(resultStream);
                Assert.True(resultStream.Length > 0);
                Assert.Equal(0, resultStream.Position); // 应该重置到开始位置

                // 验证流内容是否为有效的WAV文件
                using var reader = new WaveFileReader(resultStream);
                Assert.Equal(44100, reader.WaveFormat.SampleRate);
                Assert.Equal(2, reader.WaveFormat.Channels);
                Assert.True(reader.TotalTime.TotalSeconds > 3.0);

                resultStream.Dispose();
            }
            finally
            {
                foreach (var stream in inputStreams)
                {
                    stream?.Dispose();
                }
            }
        }

        [Fact]
        public async Task CombineAudioStreamsAsync_WithEmptyStreams_ShouldThrowArgumentException()
        {
            // Arrange
            var emptyStreams = Array.Empty<Stream>();
            var outputFile = Path.Combine(_outputDirectory, "empty_streams.wav");

            // Act & Assert
            var exception = await Assert.ThrowsAsync<ArgumentException>(
                async () => await _audioProcessor.CombineAudioStreamsAsync(emptyStreams, outputFile));

            Assert.Equal("inputStreams", exception.ParamName);
        }

        [Fact]
        public async Task CombineAudioStreamsAsync_WithNullOptions_ShouldUseDefaultOptions()
        {
            // Arrange
            var inputStreams = new List<Stream>();
            try
            {
                inputStreams.Add(new FileStream(Path.Combine(_testDataDirectory, "test1.wav"), FileMode.Open, FileAccess.Read));
                var outputFile = Path.Combine(_outputDirectory, "streams_combined_default.wav");

                // Act
                await _audioProcessor.CombineAudioStreamsAsync(inputStreams, outputFile, null);

                // Assert
                Assert.True(File.Exists(outputFile));
            }
            finally
            {
                foreach (var stream in inputStreams)
                {
                    stream?.Dispose();
                }
            }
        }

        [Fact]
        public async Task CombineAudioStreamsAsync_WithMemoryStreams_ShouldHandleCorrectly()
        {
            // Arrange
            var inputStreams = new List<Stream>();
            try
            {
                // 读取文件到内存流
                var file1Data = await File.ReadAllBytesAsync(Path.Combine(_testDataDirectory, "test1.wav"));
                var file2Data = await File.ReadAllBytesAsync(Path.Combine(_testDataDirectory, "test2.wav"));

                inputStreams.Add(new MemoryStream(file1Data));
                inputStreams.Add(new MemoryStream(file2Data));

                var outputFile = Path.Combine(_outputDirectory, "memory_streams_combined.wav");
                var options = new AudioCombineOptions
                {
                    TargetFormat = new WaveFormat(44100, 16, 2)
                };

                // Act
                await _audioProcessor.CombineAudioStreamsAsync(inputStreams, outputFile, options);

                // Assert
                Assert.True(File.Exists(outputFile));

                using var reader = new WaveFileReader(outputFile);
                Assert.Equal(44100, reader.WaveFormat.SampleRate);
                Assert.Equal(2, reader.WaveFormat.Channels);
            }
            finally
            {
                foreach (var stream in inputStreams)
                {
                    stream?.Dispose();
                }
            }
        }

        #endregion

        #region CombineAudioDataAsync 测试

        [Fact]
        public async Task CombineAudioDataAsync_WithValidDataToFile_ShouldCreateCombinedFile()
        {
            // Arrange
            var audioData = new List<byte[]>
            {
                await File.ReadAllBytesAsync(Path.Combine(_testDataDirectory, "test1.wav")),
                await File.ReadAllBytesAsync(Path.Combine(_testDataDirectory, "test2.wav"))
            };

            var outputFile = Path.Combine(_outputDirectory, "data_combined.wav");
            var options = new AudioCombineOptions
            {
                TargetFormat = new WaveFormat(44100, 16, 2),
                SilenceDuration = 0.4f,
                ResamplerQuality = 60
            };

            // Act
            await _audioProcessor.CombineAudioDataAsync(audioData, outputFile, options);

            // Assert
            Assert.True(File.Exists(outputFile));

            using var reader = new WaveFileReader(outputFile);
            Assert.Equal(44100, reader.WaveFormat.SampleRate);
            Assert.Equal(2, reader.WaveFormat.Channels);
            Assert.True(reader.TotalTime.TotalSeconds > 3.0); // 应该大于原始文件时长之和
        }

        [Fact]
        public async Task CombineAudioDataAsync_WithValidDataToByteArray_ShouldReturnCombinedData()
        {
            // Arrange
            var audioData = new List<byte[]>
            {
                await File.ReadAllBytesAsync(Path.Combine(_testDataDirectory, "test1.wav")),
                await File.ReadAllBytesAsync(Path.Combine(_testDataDirectory, "test2.wav"))
            };

            var outputFormat = AudioFormat.Wav;
            var options = new AudioCombineOptions
            {
                TargetFormat = new WaveFormat(44100, 16, 2),
                SilenceDuration = 0.3f
            };

            // Act
            var resultData = await _audioProcessor.CombineAudioDataAsync(audioData, outputFormat, options);

            // Assert
            Assert.NotNull(resultData);
            Assert.True(resultData.Length > 0);

            // 验证结果数据是否为有效的WAV文件
            using var resultStream = new MemoryStream(resultData);
            using var reader = new WaveFileReader(resultStream);
            Assert.Equal(44100, reader.WaveFormat.SampleRate);
            Assert.Equal(2, reader.WaveFormat.Channels);
            Assert.True(reader.TotalTime.TotalSeconds > 3.0);
        }

        [Fact]
        public async Task CombineAudioDataAsync_WithEmptyData_ShouldThrowArgumentException()
        {
            // Arrange
            var emptyData = Array.Empty<byte[]>();
            var outputFile = Path.Combine(_outputDirectory, "empty_data.wav");

            // Act & Assert
            var exception = await Assert.ThrowsAsync<ArgumentException>(
                async () => await _audioProcessor.CombineAudioDataAsync(emptyData, outputFile));

            Assert.Equal("inputAudioData", exception.ParamName);
        }

        [Fact]
        public async Task CombineAudioDataAsync_WithNullOptions_ShouldUseDefaultOptions()
        {
            // Arrange
            var audioData = new List<byte[]>
            {
                await File.ReadAllBytesAsync(Path.Combine(_testDataDirectory, "test1.wav"))
            };
            var outputFile = Path.Combine(_outputDirectory, "data_combined_default.wav");

            // Act
            await _audioProcessor.CombineAudioDataAsync(audioData, outputFile, null);

            // Assert
            Assert.True(File.Exists(outputFile));
        }

        [Fact]
        public async Task CombineAudioDataAsync_WithSingleFile_ShouldProcessCorrectly()
        {
            // Arrange
            var audioData = new List<byte[]>
            {
                await File.ReadAllBytesAsync(Path.Combine(_testDataDirectory, "test1.wav"))
            };

            var outputFormat = AudioFormat.Wav;
            var options = new AudioCombineOptions
            {
                TargetFormat = new WaveFormat(44100, 16, 2)
            };

            // Act
            var resultData = await _audioProcessor.CombineAudioDataAsync(audioData, outputFormat, options);

            // Assert
            Assert.NotNull(resultData);
            Assert.True(resultData.Length > 0);

            // 验证结果数据
            using var resultStream = new MemoryStream(resultData);
            using var reader = new WaveFileReader(resultStream);
            Assert.Equal(44100, reader.WaveFormat.SampleRate);
            Assert.Equal(2, reader.WaveFormat.Channels);
        }

        [Fact]
        public async Task CombineAudioDataAsync_WithMultipleIdenticalFiles_ShouldHandleCorrectly()
        {
            // Arrange
            var originalData = await File.ReadAllBytesAsync(Path.Combine(_testDataDirectory, "test1.wav"));
            var audioData = new List<byte[]>
            {
                originalData,
                originalData,
                originalData
            };

            var outputFile = Path.Combine(_outputDirectory, "identical_data_combined.wav");
            var options = new AudioCombineOptions
            {
                TargetFormat = new WaveFormat(44100, 16, 2),
                SilenceDuration = 0.1f
            };

            // Act
            await _audioProcessor.CombineAudioDataAsync(audioData, outputFile, options);

            // Assert
            var expected = await _audioProcessor.CombineAudioDataAsync(audioData, AudioFormat.Wav, options);
            var actual = await File.ReadAllBytesAsync(outputFile);
            Assert.Equal(expected, actual);

            using var reader = new WaveFileReader(new MemoryStream(actual));
            Assert.Equal(44100, reader.WaveFormat.SampleRate);
            Assert.Equal(2, reader.WaveFormat.Channels);
            Assert.True(reader.TotalTime.TotalSeconds > 6.0);
        }

        #endregion

        #region 性能和边界测试

        [Fact]
        public async Task CombineAudioFilesAsync_WithManyFiles_ShouldHandleCorrectly()
        {
            // Arrange - 创建多个小文件
            var inputFiles = new List<string>();
            for (int i = 0; i < 10; i++)
            {
                var filename = $"small_test_{i}.wav";
                CreateTestWavFile(filename, 0.5, 44100, 16, 1); // 0.5秒小文件
                inputFiles.Add(Path.Combine(_testDataDirectory, filename));
            }

            var outputFile = Path.Combine(_outputDirectory, "many_files_combined.wav");
            var options = new AudioCombineOptions
            {
                SilenceDuration = 0.1f
            };

            // Act
            await _audioProcessor.CombineAudioFilesAsync(inputFiles, outputFile, options);

            // Assert
            Assert.True(File.Exists(outputFile));

            using var reader = new WaveFileReader(outputFile);
            Assert.True(reader.TotalTime.TotalSeconds > 5.0); // 10个0.5秒文件 + 间隔
        }

        [Fact]
        public async Task MixAudioFilesAsync_WithDifferentLengthFiles_ShouldHandleCorrectly()
        {
            // Arrange
            CreateTestWavFile("short.wav", 1.0, 44100, 16, 2);
            CreateTestWavFile("long.wav", 3.0, 44100, 16, 2);

            var inputFiles = new[]
            {
                Path.Combine(_testDataDirectory, "short.wav"),
                Path.Combine(_testDataDirectory, "long.wav")
            };
            var outputFile = Path.Combine(_outputDirectory, "mixed_different_lengths.wav");

            // Act
            await _audioProcessor.MixAudioFilesAsync(inputFiles, outputFile);

            // Assert
            Assert.True(File.Exists(outputFile));

            using var reader = new WaveFileReader(outputFile);
            // 混音结果的长度应该等于最长文件的长度
            Assert.True(reader.TotalTime.TotalSeconds >= 2.8);
        }

        #endregion

        #region 错误处理测试

        [Fact]
        public async Task CombineAudioFilesAsync_WithUnsupportedOutputFormat_ShouldThrowNotSupportedException()
        {
            // Arrange
            var inputFiles = new[]
            {
                Path.Combine(_testDataDirectory, "test1.wav")
            };
            var outputFile = Path.Combine(_outputDirectory, "output.unsupported");

            // Act & Assert
            await Assert.ThrowsAsync<NotSupportedException>(
                async () => await _audioProcessor.CombineAudioFilesAsync(inputFiles, outputFile));
        }

        [Fact]
        public async Task ConvertAudioFormatAsync_WithInvalidOptions_ShouldHandleGracefully()
        {
            // Arrange
            var inputFile = Path.Combine(_testDataDirectory, "test1.wav");
            var outputFile = Path.Combine(_outputDirectory, "invalid_convert.wav");
            var options = new AudioConvertOptions
            {
                TargetFormat = new WaveFormat(1000, 8, 1), // 极低采样率
                ResamplerQuality = 1 // 最低质量
            };

            // Act & Assert
            // 应该能处理，但可能音质很差
            await _audioProcessor.ConvertAudioFormatAsync(inputFile, outputFile, options);
            Assert.True(File.Exists(outputFile));
        }

        #endregion

        [Theory]
        [InlineData(true, 44100)]
        [InlineData(false, 44100)]
        [InlineData(false, 48000)]
        public async Task EncodingRegression_Mp3PreservesOneSecondMonoToneInBothChannels(bool mix, int outputRate)
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }

            var input = Path.Combine(_testDataDirectory, "mono.wav");
            var output = Path.Combine(_outputDirectory, "tone.mp3");

            if (mix)
            {
                await _audioProcessor.MixAudioFilesAsync([input], output);
            }
            else if (outputRate == 44100)
            {
                await _audioProcessor.ConvertMonoToStereoAsync(input, output);
            }
            else
            {
                await _audioProcessor.ConvertMonoToStereoAsync(input, output,
                                new AudioConvertOptions { TargetFormat = new WaveFormat(outputRate, 16, 2) });
            }

            AssertMp3Tone(output, outputRate);
        }

        [Fact]
        public async Task EncodingRegression_MatchingStereoFormatStillEncodesTheRequestedMp3()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }

            var input = CreateFloatStereoWav();
            var output = Path.Combine(_outputDirectory, "encoded.mp3");

            await _audioProcessor.ConvertMonoToStereoAsync(input, output,
                new AudioConvertOptions { TargetFormat = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2) });

            Assert.Equal(AudioFormat.Mp3, AudioFileFormatDetector.DetectActualFormat(output));
            AssertMp3Tone(output, 44100);
        }

        [Fact]
        public async Task EncodingRegression_MatchingStereoFormatRejectsUnsupportedOutput()
        {
            var input = CreateFloatStereoWav();
            var output = Path.Combine(_outputDirectory, "encoded.unsupported");

            await Assert.ThrowsAsync<NotSupportedException>(() => _audioProcessor.ConvertMonoToStereoAsync(input, output,
                new AudioConvertOptions { TargetFormat = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2) }).AsTask());

            Assert.False(File.Exists(output));
        }

        [Fact]
        public async Task EncodingRegression_StereoPcm16WavIsConvertedWhenFloatWavIsRequested()
        {
            var input = Path.Combine(_testDataDirectory, "stereo.wav");
            var output = Path.Combine(_outputDirectory, "converted-float.wav");
            var format = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2);

            await _audioProcessor.ConvertMonoToStereoAsync(input, output, new AudioConvertOptions { TargetFormat = format });

            using var reader = new WaveFileReader(output);
            Assert.Equal(format, reader.WaveFormat);
            Assert.Equal(44100 * format.BlockAlign, reader.Length);
        }

        [Fact]
        public async Task EncodingRegression_AlreadyMatchingFloatStereoWavPreservesOtherRiffChunks()
        {
            var input = CreateFloatStereoWav();
            using (var stream = File.Open(input, FileMode.Open, FileAccess.ReadWrite))
            {
                using (var writer = new BinaryWriter(stream))
                {
                    stream.Position = stream.Length;
                    writer.Write("JUNK"u8);
                    writer.Write(4);
                    writer.Write("mark"u8);
                    stream.Position = 4;
                    writer.Write(checked((uint)(stream.Length - 8)));
                }
            }

            var output = Path.Combine(_outputDirectory, "with-chunk.wav");

            await _audioProcessor.ConvertMonoToStereoAsync(input, output,
                new AudioConvertOptions { TargetFormat = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2) });

            Assert.Equal(await File.ReadAllBytesAsync(input), await File.ReadAllBytesAsync(output));
        }

        private string CreateFloatStereoWav()
        {
            var input = Path.Combine(_testDataDirectory, "float-stereo.wav");
            using var source = new AudioFileReader(Path.Combine(_testDataDirectory, "stereo.wav"));
            WaveFileWriter.CreateWaveFile(input, source);
            return input;
        }

        private static void AssertMp3Tone(string file, int sampleRate)
        {
            using var reader = new Mp3FileReader(file);
            Assert.Equal(sampleRate, reader.WaveFormat.SampleRate);
            Assert.Equal(2, reader.WaveFormat.Channels);
            Assert.InRange(reader.TotalTime.TotalSeconds, 0.99, 1.15);

            var provider = reader.ToSampleProvider();
            var samples = new float[sampleRate / 2 * 2];
            int offset = 0;
            while (offset < samples.Length)
            {
                int read = provider.Read(samples, offset, samples.Length - offset);
                Assert.True(read > 0, "Expected at least half a second of decoded stereo samples.");
                offset += read;
            }

            // The middle quarter second of the 440 Hz fixture has 110 positive zero crossings per channel.
            for (int channel = 0; channel < 2; channel++)
            {
                int crossings = 0;
                float peak = 0;
                for (int i = sampleRate / 4 * 2 + channel; i < samples.Length; i += 2)
                {
                    if (samples[i - 2] <= 0 && samples[i] > 0)
                    {
                        crossings++;
                    }

                    peak = Math.Max(peak, Math.Abs(samples[i]));
                }
                Assert.InRange(crossings, 108, 112);
                Assert.InRange(peak, 0.15f, 0.35f);
            }
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task EncodingRegression_MatchingStereoMp3PreservesTaggedFileUnlessPresetChanges(bool leadingTag, bool changePreset)
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }

            var input = Path.Combine(_testDataDirectory, "tagged.mp3");
            using (var source = new WaveFileReader(Path.Combine(_testDataDirectory, "stereo.wav")))
            {
                using (var encoder = new global::NAudio.Lame.LameMP3FileWriter(input, source.WaveFormat, global::NAudio.Lame.LAMEPreset.STANDARD))
                {
                    source.CopyTo(encoder);
                }
            }

            if (leadingTag)
            {
                var audio = await File.ReadAllBytesAsync(input);
                var id3v2 = Id3v2Tag.Create([new("TIT2", new string('A', 1100))]);
                using var tagged = File.Create(input);
                tagged.Write(id3v2.RawData);
                tagged.Write(audio);
            }
            var tag = new byte[128];
            "TAGfixture title"u8.CopyTo(tag);
            using (var append = File.Open(input, FileMode.Append, FileAccess.Write))
            {
                append.Write(tag);
            }

            using (var stream = File.OpenRead(input))
            {
                Assert.Equal(leadingTag, Id3v2Tag.ReadTag(stream) is not null);
            }

            var output = Path.Combine(_outputDirectory, "out.mp3");
            var options = new AudioConvertOptions { TargetFormat = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2) };
            if (changePreset)
            {
                options.Mp3Preset = global::NAudio.Lame.LAMEPreset.INSANE;
            }

            await _audioProcessor.ConvertMonoToStereoAsync(input, output, options);

            var original = await File.ReadAllBytesAsync(input);
            var result = await File.ReadAllBytesAsync(output);
            if (!changePreset)
            {
                Assert.Equal(original, result);
                return;
            }
            Assert.NotEqual(original, result);
            using var reader = new Mp3FileReader(output);
            Assert.Equal(320_000, reader.ReadNextFrame().BitRate);
        }

        [Fact]
        public async Task EncodingRegression_Mp3ExtensionOnStereoWavStillRequiresEncoding()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }

            var input = Path.Combine(_testDataDirectory, "misnamed.mp3");
            File.Move(CreateFloatStereoWav(), input);
            var output = Path.Combine(_outputDirectory, "encoded.mp3");

            await _audioProcessor.ConvertMonoToStereoAsync(input, output,
                new AudioConvertOptions { TargetFormat = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2) });

            Assert.Equal(AudioFormat.Mp3, AudioFileFormatDetector.DetectActualFormat(output));
            AssertMp3Tone(output, 44100);
        }
    }
}
