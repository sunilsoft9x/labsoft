namespace LabSoft.Domain.Tests;

public sealed class SmokeTests
{
    [Fact]
    public void DomainAssembly_Loads()
    {
        Assert.Equal("LabSoft.Domain", typeof(DomainAssembly).Assembly.GetName().Name);
    }
}
