using MS.Microservice.Infrastructure.Common.NAudio;
using NAudio.Lame;
using NAudio.Wave;
using Xunit;

namespace MS.Microservice.Audio.Tests;

public sealed class AudioResourceOwnershipTests : IDisposable
{
    private static readonly WaveFormat Format = new(44100, 16, 2);
    private static readonly string Parent = Path.Combine(Path.GetTempPath(), "MS.Microservice.AudioResourceTests");
    private readonly string _directory = Path.Combine(Parent, Guid.NewGuid().ToString("N"));
    private readonly AudioProcessor _processor = new();

    public AudioResourceOwnershipTests() => Directory.CreateDirectory(_directory);

    [Theory]
    [InlineData("metadata.WaV")]
    [InlineData("metadata.Mp3")]
    public void MetadataUsesContainerLengthAndLeavesTheSuppliedStreamOpen(string name)
    {
        var path = Path.Combine(_directory, name);
        if (Path.GetExtension(path) == ".Mp3")
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }

            using var writer = new LameMP3FileWriter(path, Format, LAMEPreset.STANDARD);
            var pcm = new byte[Format.AverageBytesPerSecond];
            writer.Write(pcm, 0, pcm.Length);
        }
        else
        {
            CreateWav(name);
        }

        var encoded = File.ReadAllBytes(path);
        var fileInfo = AudioProcessorExtensions.GetAudioFileInfo(path);
        using var stream = new MemoryStream(encoded) { Position = 5 };
        var streamInfo = AudioProcessorExtensions.GetAudioStreamInfo(stream);

        Assert.Equal(path, fileInfo.FilePath);
        Assert.Equal("<Stream>", streamInfo.FilePath);
        Assert.Equal(encoded.LongLength, fileInfo.FileSize);
        Assert.Equal(encoded.LongLength, streamInfo.FileSize);
        Assert.Equal(Format.SampleRate, fileInfo.SampleRate);
        Assert.Equal(Format.Channels, fileInfo.Channels);
        Assert.Equal(Format.BitsPerSample, fileInfo.BitsPerSample);
        Assert.Equal(fileInfo.Duration, streamInfo.Duration);
        Assert.True(fileInfo.Duration > TimeSpan.Zero);
        Assert.Equal(5, stream.Position);
        Assert.Equal((int)encoded[5], stream.ReadByte());
        AssertExclusiveAccess(path);
    }

    [Fact]
    public void InvalidWavValidationReleasesFileAndFailedStreamLookupRestoresPosition()
    {
        var path = Path.Combine(_directory, "invalid.wav");
        Assert.False(_processor.ValidateAudioFile(path));
        var truncated = "RIFF0000WAVE"u8.ToArray();
        File.WriteAllBytes(path, truncated);

        Assert.False(_processor.ValidateAudioFile(path));
        AssertExclusiveAccess(path);
        using var stream = new MemoryStream(truncated) { Position = 2 };
        Assert.ThrowsAny<Exception>(() => AudioProcessorExtensions.GetAudioStreamInfo(stream));
        Assert.Equal(2, stream.Position);
    }

    [Fact]
    public async Task SameFormatConversionReleasesInputAfterSuccess()
    {
        var input = CreateWav("input.wav");
        var output = Path.Combine(_directory, "output.wav");

        await _processor.ConvertAudioFormatAsync(input, output, new()
        {
            TargetFormat = Format
        });

        AssertExclusiveAccess(input);
        using var result = new WaveFileReader(output);
        Assert.Equal(Format, result.WaveFormat);
        Assert.Equal(16, result.Length);
    }

    [Fact]
    public async Task ConversionReleasesInputWhenOutputCannotBeOpened()
    {
        var input = CreateWav("input.wav");
        var output = Path.Combine(_directory, "output.wav");
        using var lockedOutput = new FileStream(output, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);

        await Assert.ThrowsAnyAsync<IOException>(() =>
            _processor.ConvertAudioFormatAsync(input, output, new()
            {
                TargetFormat = Format
            }).AsTask());

        AssertExclusiveAccess(input);
    }

    [Fact]
    public async Task MixingReleasesEarlierReadersWhenALaterInputCannotBeOpened()
    {
        var first = CreateWav("first.wav");
        var second = CreateWav("second.wav");
        using var lockedInput = new FileStream(second, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        await Assert.ThrowsAnyAsync<IOException>(() => _processor.MixAudioFilesAsync(
            [first, second], Path.Combine(_directory, "mixed.wav"), new()
            {
                TargetFormat = Format
            }).AsTask());

        AssertExclusiveAccess(first);
    }

    [Fact]
    public async Task FileCombinationReleasesEarlierStreamsWhenALaterInputIsMissing()
    {
        var first = CreateWav("first.wav");
        var missing = Path.Combine(_directory, "missing.wav");

        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            _processor.CombineFilesToStreamAsync([first, missing], AudioFormat.Wav).AsTask());

        AssertExclusiveAccess(first);
    }

    [Fact]
    public async Task DirectoryCombineCanReplaceItsOwnOutputOnRerun()
    {
        CreateWav("first.wav");
        CreateWav("second.wav");
        var output = Path.Combine(_directory, ".", "combined.wav");
        var options = new AudioCombineOptions { TargetFormat = Format, SilenceDuration = 0 };

        await _processor.CombineDirectoryAudioFilesAsync(_directory, output, "*.wav", options);
        var firstResult = File.ReadAllBytes(output);
        var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(output, mode);
        }
        // A broad pattern can see the temporary file of another in-progress combination.
        var stagingPath = Path.Combine(_directory, Guid.NewGuid().ToString("N") + AudioProcessor.CombineStagingExtension);
        using var staging = new FileStream(stagingPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await _processor.CombineDirectoryAudioFilesAsync(_directory, output, "*", options);

        Assert.Equal(firstResult, File.ReadAllBytes(output));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(mode, File.GetUnixFileMode(output));
        }
        using var result = new WaveFileReader(output);
        Assert.Equal(32, result.Length);
    }

    [Fact]
    public async Task FileCombineRejectsItsOwnInputBeforeOpeningOutput()
    {
        var source = CreateWav("input.wav");
        var original = File.ReadAllBytes(source);
        var alias = Path.Combine(_directory, ".", "input.wav");

        await Assert.ThrowsAsync<ArgumentException>(() => _processor.CombineAudioFilesAsync([source], alias).AsTask());

        Assert.Equal(original, File.ReadAllBytes(source));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedDirectoryCombineDoesNotPublishOrLeaveTemporaryFiles(bool hasPreviousResult)
    {
        CreateWav("a.wav");
        File.WriteAllBytes(Path.Combine(_directory, "b.wav"), "invalid audio"u8.ToArray());
        var output = Path.Combine(_directory, "result.wav");
        byte[]? previous = hasPreviousResult ? File.ReadAllBytes(CreateWav("result.wav")) : null;
        var before = Directory.GetFileSystemEntries(_directory).Order().ToArray();

        await Assert.ThrowsAsync<FormatException>(() =>
            _processor.CombineDirectoryAudioFilesAsync(_directory, output, "*.wav"));

        Assert.Equal(before, Directory.GetFileSystemEntries(_directory).Order());
        if (previous is not null)
        {
            Assert.Equal(previous, File.ReadAllBytes(output));
        }
    }

    private string CreateWav(string name)
    {
        var path = Path.Combine(_directory, name);
        using var writer = new WaveFileWriter(path, Format);
        writer.Write(new byte[16], 0, 16);
        return path;
    }

    private static void AssertExclusiveAccess(string path)
    {
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    public void Dispose()
    {
        var parent = Path.GetFullPath(Parent).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var directory = Path.GetFullPath(_directory);
        if (!directory.StartsWith(parent, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The test directory must be within its temporary parent.");
        }

        Directory.Delete(directory, recursive: true);
    }
}
