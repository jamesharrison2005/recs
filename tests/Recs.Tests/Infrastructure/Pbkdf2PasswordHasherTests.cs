using Recs.Infrastructure.Security;
using Xunit;

namespace Recs.Tests.Infrastructure;

public class Pbkdf2PasswordHasherTests
{
    private readonly Pbkdf2PasswordHasher _hasher = new();

    [Fact]
    public void HashPassword_ProducesSaltedVersionedHash_AndVerifiesCorrectPassword()
    {
        var hash1 = _hasher.HashPassword("CorrectHorseBatteryStaple!");
        var hash2 = _hasher.HashPassword("CorrectHorseBatteryStaple!");

        Assert.StartsWith("v1$100000$", hash1);
        Assert.NotEqual(hash1, hash2); // unique cryptographic salt each call
        Assert.True(_hasher.VerifyPassword("CorrectHorseBatteryStaple!", hash1));
        Assert.True(_hasher.VerifyPassword("CorrectHorseBatteryStaple!", hash2));
        Assert.False(_hasher.VerifyPassword("WrongPassword!", hash1));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-hash")]
    [InlineData("v2$100000$AAAA$BBBB")]
    [InlineData("v1$-5$AAAA$BBBB")]
    [InlineData("v1$100000$not-base64!$BBBB")]
    public void VerifyPassword_ReturnsFalse_ForMalformedStoredHashes(string storedHash)
    {
        Assert.False(_hasher.VerifyPassword("Password123!", storedHash));
    }

    [Fact]
    public void HashPassword_Throws_OnNullOrEmptyPassword()
    {
        Assert.Throws<ArgumentException>(() => _hasher.HashPassword(""));
    }
}
