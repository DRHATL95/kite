using Kite.Engine;

namespace Kite.Engine.Tests;

public class RedactTests
{
    [Fact]
    public void Redact_scrubs_bearer()
    {
        var o = KiteEngine.Redact("Authorization: Bearer abc.def");
        Assert.Contains("[REDACTED]", o);
        Assert.DoesNotContain("abc.def", o);
    }
}
