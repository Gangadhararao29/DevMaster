using DevCompass.App.Host;
using Xunit;

namespace DevCompass.Tests;

public sealed class SessionTokenProviderTests
{
    [Fact]
    public void GeneratedToken_IsUrlSafeAndHighEntropy()
    {
        var providerA = new SessionTokenProvider();
        var providerB = new SessionTokenProvider();

        Assert.NotEqual(providerA.Token, providerB.Token);
        Assert.Equal(43, providerA.Token.Length); // 32 bytes Base64Url without padding
        Assert.DoesNotContain("+", providerA.Token);
        Assert.DoesNotContain("/", providerA.Token);
        Assert.DoesNotContain("=", providerA.Token);
    }

    [Fact]
    public void IsValid_MatchesExactTokenOnly()
    {
        var provider = new SessionTokenProvider();

        Assert.True(provider.IsValid(provider.Token));
        Assert.False(provider.IsValid(null));
        Assert.False(provider.IsValid(string.Empty));
        Assert.False(provider.IsValid(provider.Token + "x"));

        var mutated = (provider.Token[0] == 'A' ? 'B' : 'A') + provider.Token[1..];
        Assert.False(provider.IsValid(mutated));
    }
}
