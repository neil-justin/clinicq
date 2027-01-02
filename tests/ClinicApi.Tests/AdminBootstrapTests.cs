using ClinicApi.Security;

namespace ClinicApi.Tests;

public sealed class AdminBootstrapTests
{
    private const string LocalUrl = "postgresql://owner:database-secret@localhost:5432/clinic?sslmode=disable";
    private const string RemoteUrl = "postgresql://owner:database-secret@db.example.invalid:5432/neondb?sslmode=require";

    [Fact]
    public void ParseOptions_RequiresCommandEnvironmentAndKnownValues()
    {
        var options = AdminBootstrap.ParseOptions(
            [AdminBootstrap.CommandFlag, "--environment", "staging", "--apply", "--confirm-production"]);

        Assert.Equal("staging", options.Environment);
        Assert.True(options.Apply);
        Assert.True(options.ConfirmProduction);

        Assert.Throws<AdminBootstrapUsageException>(() => AdminBootstrap.ParseOptions(["--apply"]));
        Assert.Throws<AdminBootstrapUsageException>(() => AdminBootstrap.ParseOptions([AdminBootstrap.CommandFlag]));
        Assert.Throws<AdminBootstrapUsageException>(() =>
            AdminBootstrap.ParseOptions([AdminBootstrap.CommandFlag, "--environment", "dev"]));
        Assert.Throws<AdminBootstrapUsageException>(() =>
            AdminBootstrap.ParseOptions([AdminBootstrap.CommandFlag, "--environment"]));
        Assert.Throws<AdminBootstrapUsageException>(() =>
            AdminBootstrap.ParseOptions([AdminBootstrap.CommandFlag, "--environment", "local", "--force"]));
    }

    [Fact]
    public void DatabaseUrl_IsNormalizedAndLocalhostIsRequiredForLocalApply()
    {
        var normalized = AdminBootstrap.NormalizeDatabaseUrl($"  {LocalUrl} ");

        Assert.True(AdminBootstrap.IsLocalDatabase(normalized));
        Assert.False(AdminBootstrap.IsLocalDatabase(AdminBootstrap.NormalizeDatabaseUrl(RemoteUrl)));
        Assert.False(AdminBootstrap.IsLocalDatabase("Host=localhost,evil.example;Database=clinic;Username=owner"));
        Assert.Throws<AdminBootstrapException>(() => AdminBootstrap.NormalizeDatabaseUrl(" "));
        Assert.Throws<AdminBootstrapException>(() => AdminBootstrap.NormalizeDatabaseUrl("not-a-postgres-url"));
    }

    [Fact]
    public void EmailAndPassword_ReuseTheServerValidationRules()
    {
        Assert.Equal("first.admin@example.test", AdminBootstrap.NormalizeEmail("  First.Admin@Example.Test "));
        Assert.Throws<AdminBootstrapException>(() => AdminBootstrap.NormalizeEmail("no-at"));
        Assert.Throws<AdminBootstrapException>(() => AdminBootstrap.NormalizeEmail("a b@example.test"));

        AdminBootstrap.EnsureValidPassword("correct horse battery staple");
        Assert.Throws<AdminBootstrapException>(() => AdminBootstrap.EnsureValidPassword("short"));
        Assert.Throws<AdminBootstrapException>(() => AdminBootstrap.EnsureValidPassword(new string('x', 257)));
    }

    [Fact]
    public async Task Run_ProductionApplyWithoutConfirmation_FailsBeforePrompting()
    {
        var prompted = false;
        var output = new StringWriter();
        var error = new StringWriter();

        var code = await AdminBootstrap.RunAsync(
            [AdminBootstrap.CommandFlag, "--environment", "production", "--apply"],
            new StringReader(""),
            output,
            error,
            _ => RemoteUrl,
            () => { prompted = true; return "unused"; });

        Assert.Equal(1, code);
        Assert.False(prompted);
        Assert.Contains("--confirm-production", error.ToString());
        Assert.Equal("", output.ToString());
    }

    [Fact]
    public async Task Run_MissingDatabaseUrl_FailsBeforePrompting()
    {
        var prompted = false;
        var error = new StringWriter();

        var code = await AdminBootstrap.RunAsync(
            [AdminBootstrap.CommandFlag, "--environment", "local", "--apply"],
            new StringReader(""),
            new StringWriter(),
            error,
            _ => null,
            () => { prompted = true; return "unused"; });

        Assert.Equal(1, code);
        Assert.False(prompted);
        Assert.Contains("ADMIN_DATABASE_URL", error.ToString());
    }

    [Fact]
    public async Task Run_LocalApplyWithRemoteHost_FailsBeforePrompting()
    {
        var prompted = false;
        var error = new StringWriter();

        var code = await AdminBootstrap.RunAsync(
            [AdminBootstrap.CommandFlag, "--environment", "local", "--apply"],
            new StringReader("first.admin@example.test\n"),
            new StringWriter(),
            error,
            _ => RemoteUrl,
            () => { prompted = true; return "unused"; });

        Assert.Equal(1, code);
        Assert.False(prompted);
        Assert.Contains("local admin creation only allows localhost", error.ToString());
    }

    [Fact]
    public async Task Run_UnknownArgument_ReturnsUsageCode()
    {
        var error = new StringWriter();

        var code = await AdminBootstrap.RunAsync(
            [AdminBootstrap.CommandFlag, "--environment", "local", "--unknown"],
            new StringReader(""),
            new StringWriter(),
            error,
            _ => LocalUrl);

        Assert.Equal(2, code);
        Assert.Contains("unknown argument", error.ToString());
    }
}
