namespace ClinicApi.Waitlist;

public sealed record WaitlistRequest(Guid PatientId, Guid DoctorId);

public sealed record WaitlistResponse(
    Guid Id,
    Guid PatientId,
    Guid DoctorId,
    DateTime CreatedAtUtc,
    string PatientName,
    string DoctorName,
    int Position);

public sealed record DeadLetterResponse(
    Guid Id,
    string Type,
    int Attempts,
    DateTime FailedAtUtc,
    string LastError);
