namespace MS.Microservice.Media.Video;

public sealed record AudioExtractionOptions
{
    /// <summary>Zero-based index among audio tracks.</summary>
    public int AudioTrackIndex
    {
        get; init;
    }
    /// <summary>Trim offset from the first decoded sample of the selected audio track.</summary>
    public TimeSpan Start
    {
        get; init;
    }
    public TimeSpan? Duration
    {
        get; init;
    }
}

public sealed record AudioExtractionResult(string? Codec, int SampleRate, int Channels, TimeSpan? Duration);
