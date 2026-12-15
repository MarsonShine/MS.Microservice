using System.Security.Cryptography;
using System.Text;

namespace MS.Microservice.Core.Security.Summary;

public static class Md5
{
    public static string Encrypt(string value, Encoding encoding)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        return Encrypt(encoding.GetBytes(value));
    }

    public static string Encrypt(ReadOnlySpan<byte> bytes)
    {
        Span<byte> hash = stackalloc byte[MD5.HashSizeInBytes];
        MD5.HashData(bytes, hash);
        return Convert.ToHexString(hash);
    }
}
