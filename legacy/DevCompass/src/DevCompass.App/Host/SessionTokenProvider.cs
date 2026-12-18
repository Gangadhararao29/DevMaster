using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace DevCompass.App.Host;

public sealed class SessionTokenProvider
{
    private readonly byte[] _tokenBytes;

    public string Token { get; }

    public SessionTokenProvider(string? fixedTokenForTests = null)
    {
        if (string.IsNullOrEmpty(fixedTokenForTests))
        {
            var raw = RandomNumberGenerator.GetBytes(32);
            Token = Base64Url.EncodeToString(raw);
        }
        else
        {
            Token = fixedTokenForTests;
        }

        _tokenBytes = Encoding.UTF8.GetBytes(Token);
    }

    public bool IsValid(string? candidate)
    {
        if (string.IsNullOrEmpty(candidate))
        {
            return false;
        }

        var candidateBytes = Encoding.UTF8.GetBytes(candidate);
        return CryptographicOperations.FixedTimeEquals(candidateBytes, _tokenBytes);
    }
}
