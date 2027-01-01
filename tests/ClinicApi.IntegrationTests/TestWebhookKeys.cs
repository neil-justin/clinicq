using System.Security.Cryptography;
using System.Text;
using ClinicApi.Payments;

namespace ClinicApi.IntegrationTests;

public static class TestWebhookKeys
{
    private static readonly RSA Signer = RSA.Create(2048);
    private static readonly object Gate = new();

    public static string PublicKeyPem => Signer.ExportSubjectPublicKeyInfoPem();

    public static (string Signature, string Timestamp) Sign(
        byte[] body,
        DateTimeOffset at,
        string nonce = "nonce_test_1")
    {
        var payload = PaymentWebhookSignature.BuildSignedPayload(body, nonce);
        byte[] signature;
        lock (Gate)
        {
            signature = Signer.SignData(
                Encoding.UTF8.GetBytes(payload),
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);
        }

        return ($"nonce={nonce},v1={Convert.ToHexStringLower(signature)}",
            at.ToUnixTimeMilliseconds().ToString());
    }
}
