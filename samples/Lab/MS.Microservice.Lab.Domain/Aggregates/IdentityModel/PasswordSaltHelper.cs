using System.Security.Cryptography;

namespace MS.Microservice.Domain.Aggregates.IdentityModel
{
    public class PasswordSaltHelper
    {
        public static string Generate() => RandomNumberGenerator.GetString("0123456789abcdefghijklmnopqrstuvwxyz", 4);
    }
}
