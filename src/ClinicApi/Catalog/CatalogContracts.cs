namespace ClinicApi.Catalog;

public sealed record DoctorResponse(Guid Id, string FullName);

public sealed record ServiceResponse(Guid Id, string Name, int DurationMinutes);
