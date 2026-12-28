namespace ClinicApi.Waitlist;

public sealed record WaitlistRequest(Guid PatientId, Guid DoctorId);

public sealed record WaitlistResponse(Guid Id, Guid PatientId, Guid DoctorId, DateTime CreatedAtUtc);

public sealed record DeadLetterResponse(
    Guid Id,
    string Type,
    int Attempts,
    DateTime FailedAtUtc,
    string LastError);
