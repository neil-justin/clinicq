using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;

namespace ClinicApi.Data;

/// <summary>Shared EF model for the writer and the read-only slot-search connection.</summary>
public abstract class ClinicContextBase<TContext>(DbContextOptions<TContext> options)
    : DbContext(options) where TContext : DbContext
{
    public DbSet<Patient> Patients => Set<Patient>();
    public DbSet<Doctor> Doctors => Set<Doctor>();
    public DbSet<Service> Services => Set<Service>();
    public DbSet<Slot> Slots => Set<Slot>();
    public DbSet<Booking> Bookings => Set<Booking>();
    public DbSet<ArchivedBooking> BookingsArchive => Set<ArchivedBooking>();
    public DbSet<BookingArchiveJob> BookingArchiveJobs => Set<BookingArchiveJob>();
    public DbSet<WaitlistEntry> Waitlist => Set<WaitlistEntry>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
    public DbSet<ClinicDocument> ClinicDocuments => Set<ClinicDocument>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<OutboxDeadLetter> OutboxDeadLetters => Set<OutboxDeadLetter>();
    public DbSet<ClinicUser> Users => Set<ClinicUser>();
    public DbSet<AccountToken> AccountTokens => Set<AccountToken>();
    public DbSet<StaffInvitation> StaffInvitations => Set<StaffInvitation>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<ExternalLogin> ExternalLogins => Set<ExternalLogin>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<BookingEvent> BookingEvents => Set<BookingEvent>();
    public DbSet<AssistantDailyUsage> AssistantDailyUsage => Set<AssistantDailyUsage>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<PaymentLedgerEntry> PaymentLedgerEntries => Set<PaymentLedgerEntry>();
    public DbSet<PaymentWebhookEvent> PaymentWebhookEvents => Set<PaymentWebhookEvent>();
    public DbSet<PaymentCancellationIntent> PaymentCancellationIntents => Set<PaymentCancellationIntent>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasPostgresExtension("vector");
        modelBuilder.Entity<ClinicDocument>()
            .Property(document => document.Embedding)
            .HasColumnType($"vector({ClinicDocument.EmbeddingDimensions})");

        modelBuilder.Entity<Slot>()
            .HasOne<Doctor>().WithMany().HasForeignKey(slot => slot.DoctorId);
        modelBuilder.Entity<Slot>()
            .HasIndex(slot => slot.StartsAtUtc)
            .HasDatabaseName("IX_Slots_Available_StartsAtUtc")
            .HasFilter("NOT \"IsBooked\"");
        modelBuilder.Entity<Slot>()
            .HasIndex(slot => new { slot.DoctorId, slot.StartsAtUtc })
            .HasDatabaseName("IX_Slots_Available_DoctorId_StartsAtUtc")
            .HasFilter("NOT \"IsBooked\"");

        modelBuilder.Entity<Booking>().HasKey(booking => new { booking.Id, booking.SlotStartsAtUtc });
        modelBuilder.Entity<Booking>()
            .HasOne<Slot>().WithMany().HasForeignKey(booking => booking.SlotId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Booking>()
            .HasOne<Patient>().WithMany().HasForeignKey(booking => booking.PatientId);
        modelBuilder.Entity<Booking>()
            .HasIndex(booking => new { booking.SlotId, booking.SlotStartsAtUtc })
            .HasDatabaseName("IX_Bookings_SlotId")
            .IsUnique();
        modelBuilder.Entity<Booking>()
            .Property(booking => booking.Version).HasDefaultValue(1L).IsConcurrencyToken();

        modelBuilder.Entity<BookingEvent>()
            .HasIndex(entry => new { entry.PatientId, entry.Kind, entry.OccurredAtUtc })
            .HasDatabaseName("IX_BookingEvents_PatientId_Kind_OccurredAtUtc");
        modelBuilder.Entity<BookingEvent>()
            .HasIndex(entry => entry.OccurredAtUtc)
            .HasDatabaseName("IX_BookingEvents_OccurredAtUtc");

        modelBuilder.Entity<ArchivedBooking>().ToTable("BookingsArchive");
        modelBuilder.Entity<ArchivedBooking>().HasKey(booking => booking.Id);
        modelBuilder.Entity<BookingArchiveJob>().ToTable("BookingArchiveJobs");
        modelBuilder.Entity<BookingArchiveJob>().HasKey(job => job.Id);
        modelBuilder.Entity<BookingArchiveJob>()
            .HasIndex(job => job.MonthStartUtc)
            .HasDatabaseName("UX_BookingArchiveJobs_MonthStartUtc")
            .IsUnique();

        modelBuilder.Entity<WaitlistEntry>()
            .HasOne<Patient>().WithMany().HasForeignKey(entry => entry.PatientId);
        modelBuilder.Entity<WaitlistEntry>()
            .HasOne<Doctor>().WithMany().HasForeignKey(entry => entry.DoctorId);

        modelBuilder.Entity<IdempotencyRecord>().HasIndex(record => record.Key).IsUnique();
        modelBuilder.Entity<OutboxMessage>().HasIndex(message => message.ProcessedAtUtc);
        modelBuilder.HasSequence<long>("OutboxFencingTokenSequence");

        modelBuilder.Entity<ClinicUser>()
            .HasIndex(user => user.Email).IsUnique();
        modelBuilder.Entity<ClinicUser>()
            .Property(user => user.TokenVersion).HasDefaultValue(1L);
        modelBuilder.Entity<ClinicUser>()
            .HasOne<Patient>().WithMany().HasForeignKey(user => user.PatientId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<AccountToken>()
            .HasKey(token => token.Id);
        modelBuilder.Entity<AccountToken>()
            .HasOne<ClinicUser>().WithMany().HasForeignKey(token => token.UserId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<AccountToken>()
            .HasIndex(token => token.TokenHash)
            .HasDatabaseName("UX_AccountTokens_TokenHash")
            .IsUnique();
        modelBuilder.Entity<AccountToken>()
            .HasIndex(token => new { token.UserId, token.Purpose, token.ConsumedAtUtc })
            .HasDatabaseName("IX_AccountTokens_User_Purpose");
        modelBuilder.Entity<StaffInvitation>()
            .HasKey(invitation => invitation.Id);
        modelBuilder.Entity<StaffInvitation>()
            .HasOne<ClinicUser>().WithMany().HasForeignKey(invitation => invitation.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<StaffInvitation>()
            .HasIndex(invitation => invitation.TokenHash)
            .HasDatabaseName("UX_StaffInvitations_TokenHash")
            .IsUnique();
        modelBuilder.Entity<StaffInvitation>()
            .HasIndex(invitation => invitation.Email)
            .HasDatabaseName("IX_StaffInvitations_Email");
        modelBuilder.Entity<RefreshToken>()
            .HasKey(token => token.Id);
        modelBuilder.Entity<RefreshToken>()
            .HasOne<ClinicUser>().WithMany().HasForeignKey(token => token.UserId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<RefreshToken>()
            .HasIndex(token => token.TokenHash)
            .HasDatabaseName("UX_RefreshTokens_TokenHash")
            .IsUnique();
        modelBuilder.Entity<RefreshToken>()
            .HasIndex(token => new { token.FamilyId, token.RevokedAtUtc })
            .HasDatabaseName("IX_RefreshTokens_Family");
        modelBuilder.Entity<RefreshToken>()
            .HasIndex(token => new { token.UserId, token.RevokedAtUtc })
            .HasDatabaseName("IX_RefreshTokens_User");

        modelBuilder.Entity<ExternalLogin>()
            .HasKey(login => login.Id);
        modelBuilder.Entity<ExternalLogin>()
            .HasOne<ClinicUser>().WithMany().HasForeignKey(login => login.UserId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ExternalLogin>()
            .HasIndex(login => new { login.Provider, login.ProviderSubject })
            .HasDatabaseName("UX_ExternalLogins_Provider_Subject")
            .IsUnique();
        modelBuilder.Entity<ExternalLogin>()
            .HasIndex(login => login.UserId)
            .HasDatabaseName("IX_ExternalLogins_UserId");

        modelBuilder.Entity<AuditLog>().HasIndex(entry => entry.OccurredAtUtc);
        modelBuilder.Entity<AuditLog>().HasIndex(entry => entry.PatientId);

        modelBuilder.Entity<AssistantDailyUsage>().HasKey(usage => new { usage.Caller, usage.DayUtc });

        modelBuilder.Entity<Payment>().HasKey(payment => payment.Id);
        modelBuilder.Entity<Payment>()
            .Ignore(payment => payment.Amount)
            .Ignore(payment => payment.Refunded)
            .Ignore(payment => payment.Remaining);
        modelBuilder.Entity<Payment>()
            .Property(payment => payment.Version).HasDefaultValue(1L).IsConcurrencyToken();
        modelBuilder.Entity<Payment>()
            .HasIndex(payment => payment.IdempotencyKey)
            .HasDatabaseName("UX_Payments_IdempotencyKey")
            .IsUnique();
        modelBuilder.Entity<Payment>()
            .HasIndex(payment => payment.BookingId)
            .HasDatabaseName("UX_Payments_ActiveBookingId")
            .HasFilter("\"Status\" NOT IN ('failed', 'expired')")
            .IsUnique();
        modelBuilder.Entity<Payment>()
            .HasIndex(payment => payment.PatientId)
            .HasDatabaseName("IX_Payments_PatientId");
        modelBuilder.Entity<Payment>()
            .HasIndex(payment => new
            {
                payment.Status,
                payment.ConfirmationNextAttemptAtUtc,
                payment.ConfirmationLeaseUntilUtc,
            })
            .HasDatabaseName("IX_Payments_ConfirmationPending")
            .HasFilter("\"Status\" = 'pending' AND \"ProviderSessionId\" IS NOT NULL");
        modelBuilder.HasSequence<long>("PaymentConfirmationFencingTokenSequence");

        modelBuilder.Entity<PaymentLedgerEntry>().HasKey(entry => entry.Id);
        modelBuilder.Entity<PaymentLedgerEntry>()
            .HasOne<Payment>().WithMany().HasForeignKey(entry => entry.PaymentId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<PaymentLedgerEntry>()
            .HasIndex(entry => new { entry.PaymentId, entry.OccurredAtUtc })
            .HasDatabaseName("IX_PaymentLedgerEntries_PaymentId_OccurredAtUtc");
        modelBuilder.Entity<PaymentLedgerEntry>()
            .HasIndex(entry => entry.IdempotencyKey)
            .HasDatabaseName("UX_PaymentLedgerEntries_IdempotencyKey")
            .HasFilter("\"IdempotencyKey\" IS NOT NULL")
            .IsUnique();
        modelBuilder.Entity<PaymentLedgerEntry>()
            .HasIndex(entry => entry.ProviderReference)
            .HasDatabaseName("UX_PaymentLedgerEntries_RefundReference")
            .HasFilter("\"Kind\" = 'refund' AND \"ProviderReference\" IS NOT NULL")
            .IsUnique();

        modelBuilder.Entity<PaymentWebhookEvent>().HasKey(entry => entry.Id);
        modelBuilder.Entity<PaymentWebhookEvent>()
            .HasIndex(entry => new { entry.Provider, entry.EventId })
            .HasDatabaseName("UX_PaymentWebhookEvents_Provider_EventId")
            .IsUnique();
        modelBuilder.Entity<PaymentWebhookEvent>()
            .HasIndex(entry => new { entry.ProcessedAtUtc, entry.DeadLetteredAtUtc, entry.NextAttemptAtUtc })
            .HasDatabaseName("IX_PaymentWebhookEvents_Pending");

        modelBuilder.Entity<PaymentCancellationIntent>().HasKey(intent => intent.Id);
        modelBuilder.Entity<PaymentCancellationIntent>()
            .HasOne<Payment>().WithMany().HasForeignKey(intent => intent.PaymentId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<PaymentCancellationIntent>()
            .HasIndex(intent => intent.PaymentId)
            .HasDatabaseName("UX_PaymentCancellationIntents_PaymentId")
            .IsUnique();
        modelBuilder.Entity<PaymentCancellationIntent>()
            .HasIndex(intent => new
            {
                intent.CompletedAtUtc,
                intent.DeadLetteredAtUtc,
                intent.NextAttemptAtUtc,
                intent.LeaseUntilUtc,
            })
            .HasDatabaseName("IX_PaymentCancellationIntents_Pending")
            .HasFilter("\"CompletedAtUtc\" IS NULL AND \"DeadLetteredAtUtc\" IS NULL");
        modelBuilder.HasSequence<long>("PaymentCancellationFencingTokenSequence");
    }
}

public sealed class ClinicDbContext(DbContextOptions<ClinicDbContext> options)
    : ClinicContextBase<ClinicDbContext>(options);
