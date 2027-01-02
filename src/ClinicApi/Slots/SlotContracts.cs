namespace ClinicApi.Slots;

public sealed record SlotRequest(Guid DoctorId, DateTime StartsAtUtc);

public sealed record SlotResponse(Guid Id, Guid DoctorId, DateTime StartsAtUtc);

public sealed record SlotListItemResponse(
    Guid Id,
    Guid DoctorId,
    DateTime StartsAtUtc,
    bool IsBooked,
    string DoctorName,
    string? PatientName);

public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total);
