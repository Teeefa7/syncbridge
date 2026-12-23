using System.Security.Cryptography;
using System.Text;

namespace SyncBridge.Web.Shopify;

/// <summary>Checks X-Shopify-Hmac-Sha256: base64 HMAC-SHA256 of the raw body with the app's secret, compared in constant time.</summary>
public static class WebhookVerifier
{
    public static string Sign(string body, string secret) =>
        Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body)));

    public static bool IsValid(string body, string? header, string secret)
    {
        if (string.IsNullOrEmpty(header) || string.IsNullOrEmpty(secret)) return false;
        var expected = Encoding.UTF8.GetBytes(Sign(body, secret));
        var actual = Encoding.UTF8.GetBytes(header);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }
}
