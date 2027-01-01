// The signature of a release's checksum file. The checksums come from the same place as the installer, so they only show
// that the download is complete; the signature shows that the maintainer made the release. Its private key never is on
// GitHub (build/new-update-key.ps1 makes it, build/sign-release.ps1 uses it).

using System.Reflection;
using System.Security.Cryptography;

namespace Dilim.App.Services;

internal static class UpdateSignature
{
    /// <summary>The public key from Directory.Build.props (DilimUpdateKey), or null in a build without one.</summary>
    public static string? Key { get; } =
        typeof(UpdateSignature).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "UpdateKey")?.Value is { Length: > 0 } key ? key : null;

    /// <summary>Whether <paramref name="signature"/> (base64, ECDSA P-256 with SHA-256) was made over <paramref name="data"/>.</summary>
    public static bool IsValid(ReadOnlySpan<byte> data, string signature, string key)
    {
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
            return ecdsa.VerifyData(data, Convert.FromBase64String(signature.Trim()), HashAlgorithmName.SHA256);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return false;
        }
    }
}
