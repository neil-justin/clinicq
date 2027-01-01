namespace ClinicApi.Domain;

public record Doctor(Guid Id, string FullName)
{
    public string? Specialty { get; set; }
    public string? Bio { get; set; }
    public string? PhotoUrl { get; set; }
}
