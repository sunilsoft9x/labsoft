using LabSoft.Application;
using LabSoft.Domain;
using LabSoft.Infrastructure;

namespace LabSoft.Integration.Tests;

public sealed class SmokeTests
{
    [Fact]
    public void ApplicationAndInfrastructureAssemblies_Load()
    {
        Assert.Equal("LabSoft.Domain", typeof(DomainAssembly).Assembly.GetName().Name);
        Assert.Equal("LabSoft.Application", typeof(ApplicationAssembly).Assembly.GetName().Name);
        Assert.Equal("LabSoft.Infrastructure", typeof(InfrastructureAssembly).Assembly.GetName().Name);
    }
}
