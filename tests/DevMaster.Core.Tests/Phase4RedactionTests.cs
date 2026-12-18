using DevMaster.Core.Validation;

namespace DevMaster.Core.Tests;

public sealed class Phase4RedactionTests
{
    [Fact]
    public void SensitiveDataRedactor_RedactsTokensPasswordsAndConnectionStrings()
    {
        var input = "Authorization: Bearer secret-jwt-token-123 password=MySuperSecret123; Server=db;Pwd=DbPass!; https://user:pass123@registry.example.com/pkg";
        var redacted = SensitiveDataRedactor.Redact(input);

        Assert.DoesNotContain("secret-jwt-token-123", redacted);
        Assert.DoesNotContain("MySuperSecret123", redacted);
        Assert.DoesNotContain("DbPass!", redacted);
        Assert.DoesNotContain("pass123", redacted);
        Assert.Contains("[REDACTED]", redacted);
    }
}
