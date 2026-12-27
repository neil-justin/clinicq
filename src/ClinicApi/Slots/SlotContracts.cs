namespace ClinicApi.Slots;

public sealed record SlotRequest(Guid DoctorId, DateTime StartsAtUtc);

public sealed record SlotResponse(Guid Id, Guid DoctorId, DateTime StartsAtUtc);

public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total);
