using ClinicApi.Domain;
using ClinicApi.Security;
using Microsoft.IdentityModel.JsonWebTokens;

namespace ClinicApi.Tests;

public class AuthTests
{
    [Fact]
    public void PasswordHasher_VerifiesCorrectPasswordAndRejectsWrongOne()
    {
        var stored = PasswordHasher.Hash("correct horse battery staple");

        Assert.True(PasswordHasher.Verify("correct horse battery staple", stored));
        Assert.False(PasswordHasher.Verify("wrong password", stored));
        Assert.NotEqual(stored, PasswordHasher.Hash("correct horse battery staple"));
    }

    [Fact]
    public void PasswordHasher_AcceptsHashGeneratedByAdminScript()
    {
        const string stored = "AQAAAAIAAYagAAAAEAABAgMEBQYHCAkKCwwNDg+HNphercic/uMU10oVOJcFooxzoeSLoVHx/CnyVEI1LA==";

        Assert.True(PasswordHasher.Verify("correct horse battery staple", stored));
        Assert.False(PasswordHasher.Verify("wrong password", stored));
    }

    [Fact]
    public void PasswordHasher_RejectsMalformedHash()
    {
        Assert.False(PasswordHasher.Verify("anything", "not-a-hash"));
    }

    [Fact]
    public void TokenIssuer_ProducesRoleAndPatientClaimsWithLifetime()
    {
        var now = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);
        var issuer = new AuthTokenIssuer(
            "unit-test-signing-key-at-least-32-bytes",
            "clinic-api",
            "clinic-clients",
            60,
            new FixedTime(now));
        var patientId = Guid.NewGuid();
        var user = new ClinicUser(Guid.NewGuid(), "patient@example.test", ClinicAuth.PatientRole, patientId, "");
        var token = issuer.Issue(user);
        var jwt = new JsonWebTokenHandler().ReadJsonWebToken(token.Token);

        Assert.Equal(ClinicAuth.PatientRole, jwt.GetClaim("role").Value);
        Assert.Equal(patientId.ToString(), jwt.GetClaim(ClinicAuth.PatientIdClaim).Value);
        Assert.Equal(now.UtcDateTime.AddMinutes(60), token.ExpiresAtUtc);
    }

    [Fact]
    public void TokenIssuer_IssuesAdminRoleWithoutPatientClaim()
    {
        var now = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);
        var issuer = new AuthTokenIssuer(
            "unit-test-signing-key-at-least-32-bytes",
            "clinic-api",
            "clinic-clients",
            60,
            new FixedTime(now));
        var user = new ClinicUser(Guid.NewGuid(), "admin@example.test", ClinicAuth.AdminRole, null, "");
        var token = issuer.Issue(user);
        var jwt = new JsonWebTokenHandler().ReadJsonWebToken(token.Token);

        Assert.Equal(ClinicAuth.AdminRole, jwt.GetClaim("role").Value);
        Assert.DoesNotContain(jwt.Claims, claim => claim.Type == ClinicAuth.PatientIdClaim);
    }

    [Theory]
    [InlineData(ClinicAuth.PatientRole, ClinicAuth.PatientSelfPolicy, true)]
    [InlineData(ClinicAuth.PatientRole, ClinicAuth.ClinicOperationsPolicy, false)]
    [InlineData(ClinicAuth.PatientRole, ClinicAuth.StaffManagementPolicy, false)]
    [InlineData(ClinicAuth.StaffRole, ClinicAuth.PatientSelfPolicy, false)]
    [InlineData(ClinicAuth.StaffRole, ClinicAuth.ClinicOperationsPolicy, true)]
    [InlineData(ClinicAuth.StaffRole, ClinicAuth.StaffManagementPolicy, false)]
    [InlineData(ClinicAuth.AdminRole, ClinicAuth.PatientSelfPolicy, false)]
    [InlineData(ClinicAuth.AdminRole, ClinicAuth.ClinicOperationsPolicy, true)]
    [InlineData(ClinicAuth.AdminRole, ClinicAuth.StaffManagementPolicy, true)]
    public void RoleCapabilities_MapEachRoleToItsCapabilities(
        string role, string capability, bool expected)
    {
        var user = Principal(role);

        Assert.Equal(expected, ClinicAuth.HasCapability(user, capability));
    }

    [Theory]
    [InlineData(ClinicAuth.PatientRole, ClinicAuth.PatientRole)]
    [InlineData(ClinicAuth.StaffRole, ClinicAuth.StaffRole)]
    [InlineData(ClinicAuth.AdminRole, ClinicAuth.AdminRole)]
    public void RoleOf_RecordsTheCallersActualRole(string role, string expected)
    {
        Assert.Equal(expected, ClinicAuth.RoleOf(Principal(role)));
    }

    private static System.Security.Claims.ClaimsPrincipal Principal(string role) =>
        new(new System.Security.Claims.ClaimsIdentity(
            [new System.Security.Claims.Claim("role", role)], "test", "sub", "role"));

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
