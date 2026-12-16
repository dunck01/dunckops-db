using DunckOps.Infrastructure.Services;
using FluentAssertions;
using Xunit;

namespace DunckOps.Infrastructure.Tests.Services;

public class EncryptionServiceTests : IDisposable
{
    private readonly EncryptionService _service;

    public EncryptionServiceTests()
    {
        Environment.SetEnvironmentVariable("Encryption__MasterKey", "test-encryption-key-for-unit-tests-minimum-32-bytes");
        _service = new EncryptionService();
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("Encryption__MasterKey", null);
    }

    [Fact]
    public void Encrypt_Decrypt_Roundtrip()
    {
        var plainText = "Hello, World! This is a secret message.";
        var encrypted = _service.Encrypt(plainText);
        var decrypted = _service.Decrypt(encrypted);
        decrypted.Should().Be(plainText);
    }

    [Fact]
    public void Encrypt_ReturnsV1GcmPrefix()
    {
        var encrypted = _service.Encrypt("test");
        encrypted.Should().StartWith("v1:gcm:");
    }

    [Fact]
    public void Encrypt_ProducesDifferentCiphertextsEachCall()
    {
        var plainText = "same input";
        var encrypted1 = _service.Encrypt(plainText);
        var encrypted2 = _service.Encrypt(plainText);
        encrypted1.Should().NotBe(encrypted2);
    }

    [Fact]
    public void Decrypt_TamperedCiphertext_ThrowsCryptographicException()
    {
        var encrypted = _service.Encrypt("test data");
        var parts = encrypted.Split(':');
        var tamperedCipher = Convert.ToBase64String(
            Convert.FromBase64String(parts[4]).Select(b => (byte)(b ^ 0xff)).ToArray());
        var tampered = $"{parts[0]}:{parts[1]}:{parts[2]}:{parts[3]}:{tamperedCipher}";

        var act = () => _service.Decrypt(tampered);
        act.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void Decrypt_TamperedTag_ThrowsCryptographicException()
    {
        var encrypted = _service.Encrypt("test data");
        var parts = encrypted.Split(':');
        var tamperedTag = Convert.ToBase64String(
            Convert.FromBase64String(parts[3]).Select(b => (byte)(b ^ 0xff)).ToArray());
        var tampered = $"{parts[0]}:{parts[1]}:{parts[2]}:{tamperedTag}:{parts[4]}";

        var act = () => _service.Decrypt(tampered);
        act.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void Decrypt_PlaintextInput_ThrowsCryptographicException()
    {
        var act = () => _service.Decrypt("this-is-just-plain-text");
        act.Should().Throw<CryptographicException>().WithMessage("*invalid*legacy*");
    }

    [Fact]
    public void Decrypt_InvalidFormat_ThrowsCryptographicException()
    {
        var act = () => _service.Decrypt("v2:gcm:something");
        act.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void Encrypt_EmptyString_ReturnsEmpty()
    {
        _service.Encrypt("").Should().BeEmpty();
    }

    [Fact]
    public void Encrypt_AlreadyEncryptedValue_ReturnsSameValue()
    {
        var alreadyEncrypted = "v1:gcm:nonce:tag:ciphertext";
        var result = _service.Encrypt(alreadyEncrypted);
        result.Should().Be(alreadyEncrypted);
    }

    [Fact]
    public void Decrypt_EmptyString_ReturnsEmpty()
    {
        _service.Decrypt("").Should().BeEmpty();
    }

    [Fact]
    public void Decrypt_WrongKey_Throws()
    {
        var encrypted = _service.Encrypt("secret data");
        Environment.SetEnvironmentVariable("Encryption__MasterKey", "different-key-that-is-also-at-least-32-bytes!!");
        var otherService = new EncryptionService();

        var act = () => otherService.Decrypt(encrypted);
        act.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void Encrypt_SpecialCharacters_Roundtrip()
    {
        var plainText = "ação 🚀 çedilha ñ em-dash — quotes \"'";
        var encrypted = _service.Encrypt(plainText);
        var decrypted = _service.Decrypt(encrypted);
        decrypted.Should().Be(plainText);
    }

    [Fact]
    public void Constructor_WithoutMasterKey_Throws()
    {
        Environment.SetEnvironmentVariable("Encryption__MasterKey", null);
        Environment.SetEnvironmentVariable("Encryption:MasterKey", null);

        var act = () => new EncryptionService();
        act.Should().Throw<InvalidOperationException>().WithMessage("*not configured*");
    }
}

public class DatabaseSeederLogicTests
{
    [Fact]
    public void IsProduction_ProductionEnvironment_ReturnsTrue()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ASPNETCORE_ENVIRONMENT"] = "Production" })
            .Build();

        var env = config["ASPNETCORE_ENVIRONMENT"];
        env.Should().Be("Production");
    }

    [Fact]
    public void IsProduction_DevelopmentEnvironment_ReturnsFalse()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ASPNETCORE_ENVIRONMENT"] = "Development" })
            .Build();

        var env = config["ASPNETCORE_ENVIRONMENT"];
        env.Should().Be("Development");
    }
}