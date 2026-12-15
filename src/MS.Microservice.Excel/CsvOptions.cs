using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace MS.Microservice.Infrastructure.Utils;

/// <summary>CSV syntax, encoding and per-record limits. No header or type conversion is implicit.</summary>
public sealed record CsvOptions
{
    private const string CrLf = "\r\n";
    private const string Lf = "\n";
    private const string Cr = "\r";

    public char Delimiter { get; init; } = ',';

    [StringSyntax("MS.Choice", CrLf, Lf, Cr)]
    public string NewLine { get; init; } = CrLf;

    public Encoding Encoding { get; init; } = new UTF8Encoding(false, true);
    public int MaxRecordChars { get; init; } = 1_048_576;
    public int MaxColumns { get; init; } = 16_384;

    internal void Validate()
    {
        if (Delimiter is '"' or '\r' or '\n' or '\0' or '\uFEFF' || char.IsSurrogate(Delimiter))
        {
            throw new ArgumentException("The delimiter cannot be a quote, newline, NUL, BOM or surrogate.", nameof(Delimiter));
        }

        if (NewLine is not (CrLf or Lf or Cr))
        {
            throw new ArgumentException("The output newline must be CRLF, LF or CR.", nameof(NewLine));
        }
        ArgumentNullException.ThrowIfNull(Encoding);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxRecordChars);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxColumns);
    }
}
