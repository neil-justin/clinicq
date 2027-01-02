using System.Security.Cryptography;
using System.Text;

namespace ClinicApi.Security;

/// <summary>Creates and hashes single-use account tokens; only the hash is stored.</summary>
public static class AccountTokens
{
    public const string VerifyEmailPurpose = "verify_email";
    public const string ResetPasswordPurpose = "reset_password";
    public const string StaffInvitePurpose = "staff_invite";

    public static (string Raw, string Hash) Create()
    {
        var raw = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        return (raw, Hash(raw));
    }

    public static string Hash(string raw) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
}
