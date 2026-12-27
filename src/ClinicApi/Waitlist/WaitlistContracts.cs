namespace ClinicApi.Waitlist;

public sealed record WaitlistRequest(Guid PatientId, Guid DoctorId);

public sealed record WaitlistResponse(Guid Id, Guid PatientId, Guid DoctorId, DateTime CreatedAtUtc);
