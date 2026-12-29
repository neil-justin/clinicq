namespace ClinicApi.Domain;

/// <summary>Links an external identity provider subject to one clinic user.</summary>
public sealed class ExternalLogin
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Provider { get; set; } = "";
    public string ProviderSubject { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
}
