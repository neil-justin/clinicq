namespace ClinicApi.Bookings;

public sealed record BookingRequest(Guid SlotId, Guid PatientId);

public sealed record BookingResponse(Guid Id, Guid SlotId, Guid PatientId, DateTime CreatedAtUtc);

public sealed record BookingRescheduleRequest(Guid SlotId);

public sealed record BookingListItemResponse(
    Guid Id,
    Guid SlotId,
    Guid PatientId,
    DateTime CreatedAtUtc,
    DateTime SlotStartsAtUtc,
    long Version,
    string PatientName,
    string DoctorName);

public sealed record BookingArchiveJobResponse(
    Guid Id,
    DateTime MonthStartUtc,
    string Status,
    long TotalRows,
    long MovedRows,
    DateTime RequestedAtUtc,
    DateTime? StartedAtUtc,
    DateTime? CompletedAtUtc,
    string? Error);

public sealed record BookingArchiveStartResponse(IReadOnlyList<BookingArchiveJobResponse> Jobs);
