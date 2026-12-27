using System.Diagnostics.Metrics;

namespace ClinicApi.Platform;

public static class ClinicMetrics
{
    public const string MeterName = "ClinicApi";

    private static readonly Meter Meter = new(MeterName);
    private static double _outboxLagSeconds;
    private static double _paymentConfirmationLagSeconds;
    private static double _paymentCancellationRefundLagSeconds;

    public static readonly Counter<long> BookingsCreated =
        Meter.CreateCounter<long>("clinic.bookings.created", description: "Bookings created successfully.");

    public static readonly Counter<long> SlotSearchDbLoads =
        Meter.CreateCounter<long>("clinic.slotsearch.db_loads", description: "Slot search loads that reached the database.");

    public static readonly ObservableGauge<double> OutboxLag =
        Meter.CreateObservableGauge(
            "clinic.outbox.lag",
            () => _outboxLagSeconds,
            unit: "s",
            description: "Age in seconds of the oldest pending outbox message.");

    public static readonly Counter<long> PaymentDrift =
        Meter.CreateCounter<long>(
            "clinic.payments.drift",
            description: "Payment state or amount drift observed between local records and provider events or reconciliation.");

    public static readonly ObservableGauge<double> PaymentConfirmationLag =
        Meter.CreateObservableGauge(
            "clinic.payments.confirmation_lag",
            () => _paymentConfirmationLagSeconds,
            unit: "s",
            description: "Seconds past due of the oldest pending payment checkout session awaiting confirmation.");

    public static readonly ObservableGauge<double> PaymentCancellationRefundLag =
        Meter.CreateObservableGauge(
            "clinic.payments.cancellation_refund_lag",
            () => _paymentCancellationRefundLagSeconds,
            unit: "s",
            description: "Seconds past due of the oldest cancellation refund intent awaiting processing.");

    public static void SetOutboxLag(double seconds) => _outboxLagSeconds = seconds;

    public static void SetPaymentConfirmationLag(double seconds) =>
        _paymentConfirmationLagSeconds = seconds;

    public static void SetPaymentCancellationRefundLag(double seconds) =>
        _paymentCancellationRefundLagSeconds = seconds;

    public static void RecordPaymentDrift() => PaymentDrift.Add(1);
}
