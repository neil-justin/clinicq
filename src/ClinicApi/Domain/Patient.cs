namespace ClinicApi.Domain;

public record Patient(Guid Id, string Name, string Email)
{
    public DateTime? ErasedAtUtc { get; set; }
}
