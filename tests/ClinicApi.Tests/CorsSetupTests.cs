using ClinicApi.Security;

namespace ClinicApi.Tests;

public class CorsSetupTests
{
    [Fact]
    public void ParseOrigins_TrimsTrailingSlashesAndDropsInvalidValues()
    {
        var origins = CorsSetup.ParseOrigins("https://clinicq.pages.dev/, http://localhost:4200, not a url");

        Assert.Equal(["https://clinicq.pages.dev", "http://localhost:4200"], origins);
    }

    [Fact]
    public void ParseOrigins_FallsBackToLocalhostWhenBlank()
    {
        Assert.Equal([CorsSetup.DefaultOrigins], CorsSetup.ParseOrigins(" "));
    }
}
