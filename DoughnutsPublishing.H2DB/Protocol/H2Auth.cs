using System.Security.Cryptography;
using System.Text;

namespace DoughnutsPublishing.H2DB.Protocol;

internal static class H2Auth
{
    /// <summary>SHA-256 over UTF-16BE "USER@" + password. An empty user with an empty password is sent as no bytes.</summary>
    public static byte[] HashPassword(string user, string password)
    {
        if (user.Length == 0 && password.Length == 0) return [];
        var text = Encoding.BigEndianUnicode.GetBytes(user.ToUpperInvariant() + "@" + password);
        var hash = SHA256.HashData(text);
        CryptographicOperations.ZeroMemory(text);
        return hash;
    }

    public static string NewSessionId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
}
