using MS.Microservice.Core.IO;
using MS.Microservice.ValueObjects;

namespace MS.Microservice.Lab.Persistence.Tools;

[ValueObject]
internal sealed partial class CatalogRevisionSource
{
    internal static CatalogRevisionSource Tombstone { get; } = Create(false, null, null);

    public bool IsDocument
    {
        get;
    }
    public string? FileKey
    {
        get;
    }
    public string? Source
    {
        get;
    }

    private static string? NormalizeAndValidate(ref bool isDocument, ref string? fileKey, ref string? source)
    {
        if (isDocument)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fileKey);
            ArgumentException.ThrowIfNullOrWhiteSpace(source);
            StoredFileKey.Validate(fileKey);
        }
        else if (fileKey is not null || source is not null)
        {
            return "A tombstone cannot reference an uploaded file.";
        }

        return null;
    }
}
