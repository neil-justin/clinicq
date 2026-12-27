namespace ClinicApi.Domain;

/// <summary>
/// Durable request to expire a pending checkout or refund the remaining deposit after a
/// booking is cancelled before its start time, so cancellation does not depend on the provider.
/// </summary>
public sealed class PaymentCancellationIntent
{
    public Guid Id { get; set; }
    public Guid PaymentId { get; set; }
    public Guid BookingId { get; set; }
    public Guid PatientId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public DateTime? DeadLetteredAtUtc { get; set; }
    public string? LastError { get; set; }
    public int Attempts { get; set; }
    public DateTime? NextAttemptAtUtc { get; set; }
    public Guid? LeaseOwner { get; set; }
    public long? LeaseToken { get; set; }
    public DateTime? LeaseUntilUtc { get; set; }
}
