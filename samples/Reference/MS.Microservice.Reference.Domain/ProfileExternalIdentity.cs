using System.Text;
using MS.Microservice.ValueObjects;

namespace MS.Microservice.Reference.Domain;

[ValueObject(nameof(Issuer), nameof(Subject))]
internal sealed partial class ProfileExternalIdentity
{
    public string Issuer
    {
        get;
    }
    public string Subject
    {
        get;
    }

    internal static ProfileExternalIdentity Require(string issuer, string subject)
    {
        if (TryCreate(issuer ?? string.Empty, subject ?? string.Empty, out var identity, out var error))
        {
            return identity;
        }

        throw new ProfileValidationException(error) { Reason = ProfileValidationException.Identity };
    }

    internal static void Validate(string issuer, string subject)
    {
        if (ValidationError(issuer, subject) is { } error)
        {
            throw new ProfileValidationException(error) { Reason = ProfileValidationException.Identity };
        }
    }

    private static string? NormalizeAndValidate(ref string issuer, ref string subject)
        => ValidationError(issuer, subject);

    private static string? ValidationError(string issuer, string subject)
    {
        if (string.IsNullOrWhiteSpace(issuer) || string.IsNullOrWhiteSpace(subject)
            || issuer.Length > 512 || subject.Length > 255
            || Encoding.UTF8.GetByteCount(issuer) + Encoding.UTF8.GetByteCount(subject) > 2000
            || !Uri.TryCreate(issuer, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
        {
            return "A bounded absolute issuer and a nonempty external subject are required.";
        }

        return null;
    }
}
