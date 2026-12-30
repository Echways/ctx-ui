using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;

namespace CtxUi.Connect.Tests;

public sealed class TokenKeysTests : IDisposable
{
    private readonly DirectoryInfo _keys = Directory.CreateTempSubdirectory("ctx-ui-keys-");
    private readonly IDataProtectionProvider _protection;

    public TokenKeysTests()
    {
        _protection = DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(_keys.FullName, "protection")));
    }

    [Fact]
    public void Keys_are_created_once_sealed_and_private()
    {
        var first = TokenKeys.LoadOrCreate(_keys.FullName, _protection);
        var second = TokenKeys.LoadOrCreate(_keys.FullName, _protection);

        Assert.Equal(first.Signing.Rsa!.ExportParameters(false).Modulus,
            second.Signing.Rsa!.ExportParameters(false).Modulus);
        Assert.Equal(first.Encryption.Rsa!.ExportParameters(false).Modulus,
            second.Encryption.Rsa!.ExportParameters(false).Modulus);
        Assert.NotEqual(first.Signing.Rsa.ExportParameters(false).Modulus,
            first.Encryption.Rsa.ExportParameters(false).Modulus);
        Assert.Equal(2048, first.Signing.KeySize);
        foreach (var name in new[] { "oauth-signing.key", "oauth-encryption.key" })
        {
            var path = Path.Combine(_keys.FullName, name);
            Assert.DoesNotContain("PRIVATE KEY", Encoding.UTF8.GetString(File.ReadAllBytes(path)));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
    }

    [Fact]
    public void Unreadable_keys_are_preserved_for_recovery()
    {
        var old = TokenKeys.LoadOrCreate(_keys.FullName, _protection);
        var stranger = DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(_keys.FullName, "other")));

        var signing = Path.Combine(_keys.FullName, TokenKeys.SigningFile);
        var encryption = Path.Combine(_keys.FullName, TokenKeys.EncryptionFile);
        var originalSigning = File.ReadAllBytes(signing);
        var originalEncryption = File.ReadAllBytes(encryption);

        Assert.ThrowsAny<CryptographicException>(() => TokenKeys.LoadOrCreate(_keys.FullName, stranger));

        Assert.Equal(originalSigning, File.ReadAllBytes(signing));
        Assert.Equal(originalEncryption, File.ReadAllBytes(encryption));
        var recovered = TokenKeys.LoadOrCreate(_keys.FullName, _protection);
        Assert.Equal(old.Signing.KeyId, recovered.Signing.KeyId);
        Assert.Equal(old.Encryption.KeyId, recovered.Encryption.KeyId);
    }

    public void Dispose()
    {
        _keys.Delete(true);
    }
}
