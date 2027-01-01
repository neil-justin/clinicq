namespace ClinicApi.Catalog;

public sealed record DoctorResponse(
    Guid Id, string FullName, string? Specialty, string? Bio, string? PhotoUrl);

public sealed record ServiceResponse(Guid Id, string Name, int DurationMinutes);
