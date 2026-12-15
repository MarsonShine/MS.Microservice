using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using MS.Microservice.Documents.Internal;

namespace MS.Microservice.Documents.Word;

internal static class WordPackage
{
    internal static OpenSettings Settings(WordTemplateLimits limits) => Settings(limits.MaximumXmlCharactersPerPart);

    internal static OpenSettings Settings(long maximumXmlCharactersPerPart) => new()
    {
        AutoSave = false,
        MaxCharactersInPart = maximumXmlCharactersPerPart
    };

    internal static void Validate(WordprocessingDocument document, CancellationToken cancellationToken)
    {
        if (document.DocumentType != WordprocessingDocumentType.Document || document.DigitalSignatureOriginPart is not null)
        {
            throw new NotSupportedException("Only unsigned DOCX documents are supported.");
        }

        if (document.MainDocumentPart?.DocumentSettingsPart?.Settings?
                    .GetFirstChild<DocumentFormat.OpenXml.Wordprocessing.DocumentProtection>()?.Enforcement?.Value == true)
        {
            throw new NotSupportedException("Protected documents cannot be filled.");
        }

        var error = new OpenXmlValidator(FileFormatVersions.Microsoft365) { MaxNumberOfErrors = 1 }
                    .Validate(document, cancellationToken).FirstOrDefault();
        if (error is not null)
        {
            throw new InvalidDataException($"Invalid DOCX: {error.Description}");
        }
    }

    internal static Task CheckAsync(MemoryStream data, WordTemplateLimits limits, CancellationToken cancellationToken) =>
        CheckAsync(data, new WordPackageLimits(limits.MaximumEntries, limits.MaximumExpandedBytes, limits.MaximumXmlCharactersPerPart), cancellationToken);

    internal static async Task CheckAsync(MemoryStream data, WordPackageLimits limits, CancellationToken cancellationToken)
    {
        data.Position = 0;
        using var archive = new ZipArchive(data, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count > limits.MaximumEntries)
        {
            throw new InvalidDataException("DOCX has too many ZIP entries.");
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long declared = 0;
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!names.Add(entry.FullName))
            {
                throw new InvalidDataException("DOCX has duplicate ZIP entries.");
            }

            if (entry.Length > limits.MaximumExpandedBytes - declared)
            {
                throw new InvalidDataException("Expanded DOCX exceeds the byte limit.");
            }

            declared += entry.Length;
        }
        var types = archive.GetEntry("[Content_Types].xml") ?? throw new InvalidDataException("Missing DOCX content types.");
        XDocument contentTypes;
        using (var stream = types.Open())
        {
            using (var reader = XmlReader.Create(stream, XmlSettings(limits)))
            {
                contentTypes = await XDocument.LoadAsync(reader, LoadOptions.None, cancellationToken).ConfigureAwait(false);
            }
        }

        XNamespace ns = "http://schemas.openxmlformats.org/package/2006/content-types";
        var defaults = contentTypes.Root?.Elements(ns + "Default").ToDictionary(
            node => (string)node.Attribute("Extension")!, node => (string)node.Attribute("ContentType")!, StringComparer.OrdinalIgnoreCase) ?? [];
        var overrides = contentTypes.Root?.Elements(ns + "Override").ToDictionary(
            node => ((string)node.Attribute("PartName")!).TrimStart('/'), node => (string)node.Attribute("ContentType")!, StringComparer.OrdinalIgnoreCase) ?? [];
        byte[]? binaryScratch = null;
        long actual = 0;
        foreach (var entry in archive.Entries)
        {
            overrides.TryGetValue(entry.FullName, out var type);
            if (type is null)
            {
                defaults.TryGetValue(Path.GetExtension(entry.FullName).TrimStart('.'), out type);
            }
            using var stream = new ExpandedPartStream(entry.Open(), limits.MaximumExpandedBytes - actual, cancellationToken);
            if (entry.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
                || entry.FullName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)
                || type?.EndsWith("xml", StringComparison.OrdinalIgnoreCase) == true)
            {
                try
                {
                    using var xml = XmlReader.Create(stream, XmlSettings(limits));
                    while (await xml.ReadAsync().ConfigureAwait(false))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (xml.Depth == 0 && type?.Contains(".wordprocessingml.", StringComparison.OrdinalIgnoreCase) == true
                            && xml.NamespaceURI == "http://purl.oclc.org/ooxml/wordprocessingml/main")
                        {
                            throw new NotSupportedException("Strict DOCX is not supported.");
                        }
                    }
                }
                catch (Exception error) when (error is XmlException or NotSupportedException)
                {
                    // As before, a corrupt or oversized entry takes precedence over its XML error.
                    await stream.DrainAsync().ConfigureAwait(false);
                    throw;
                }
                await stream.DrainAsync().ConfigureAwait(false);
            }
            else
            {
                await stream.DrainAsync(binaryScratch ??= new byte[81920]).ConfigureAwait(false);
            }
            actual += stream.BytesRead;
        }
        data.Position = 0;
    }

    private static XmlReaderSettings XmlSettings(WordPackageLimits limits) => new()
    {
        Async = true,
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = limits.MaximumXmlCharactersPerPart
    };
}

internal readonly record struct WordPackageLimits(int MaximumEntries, long MaximumExpandedBytes, long MaximumXmlCharactersPerPart);
