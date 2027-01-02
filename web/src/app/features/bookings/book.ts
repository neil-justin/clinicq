import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { ApiError, ClinicApi } from '../../core/api/clinic-api';
import { isServiceUnavailable } from '../../core/api/service-errors';
import type { PatientResponse } from '../../core/api/generated/models';
import { formatClinicDate, formatClinicTime } from '../../shared/patient-format';
import { ServiceUnavailableAlert } from '../../shared/service-unavailable-alert';
import { createSkeletonLoading } from '../../shared/skeleton-loading';

@Component({
  selector: 'app-book',
  imports: [RouterLink, ServiceUnavailableAlert],
  templateUrl: './book.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Book implements OnInit {
  private readonly api = inject(ClinicApi);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);

  readonly slotId = signal('');
  readonly doctorName = signal('Clinic doctor');
  readonly startsAt = signal('');
  readonly profile = signal<PatientResponse | null>(null);
  readonly bookedStarts = signal<Set<number>>(new Set());
  readonly timeConflict = computed(() => {
    const start = this.startsAt();
    return start !== '' && this.bookedStarts().has(new Date(start).getTime());
  });
  readonly consent = signal(false);
  private readonly skeleton = createSkeletonLoading(() => !this.profile());
  readonly loadingProfile = this.skeleton.loading;
  readonly skeletonVisible = this.skeleton.visible;
  readonly profileError = signal(false);
  readonly profileUnavailable = signal(false);
  readonly submitting = signal(false);
  readonly error = signal<string | null>(null);
  readonly slotTaken = signal(false);

  readonly formatClinicDate = formatClinicDate;
  readonly formatClinicTime = formatClinicTime;

  ngOnInit(): void {
    const params = this.route.snapshot.queryParamMap;
    this.slotId.set(params.get('slotId') ?? '');
    this.doctorName.set(params.get('doctor') ?? 'Clinic doctor');
    this.startsAt.set(params.get('start') ?? '');
    this.loadProfile();
  }

  loadProfile(): void {
    this.skeleton.start();
    this.profileError.set(false);
    this.profileUnavailable.set(false);
    this.api.getMyProfile().subscribe({
      next: (profile) => {
        this.profile.set(profile);
        this.skeleton.stop();
        this.api
          .listBookings({ pageSize: 100 })
          .pipe(finalize(() => this.skeleton.stop()))
          .subscribe({
            next: ({ items }) =>
              this.bookedStarts.set(
                new Set(items.map((booking) => new Date(booking.slotStartsAtUtc).getTime())),
              ),
            error: () => this.bookedStarts.set(new Set()),
          });
      },
      error: (error: unknown) => {
        this.skeleton.stop();
        this.profileUnavailable.set(isServiceUnavailable(error));
        this.profileError.set(true);
      },
    });
  }

  submit(): void {
    const patient = this.profile();
    if (!patient || !this.slotId() || !this.consent() || this.submitting() || this.timeConflict()) return;
    this.submitting.set(true);
    this.error.set(null);
    this.slotTaken.set(false);
    this.api
      .createBooking(this.slotId(), patient.id, crypto.randomUUID())
      .pipe(finalize(() => this.submitting.set(false)))
      .subscribe({
        next: (booking) => {
          void this.router.navigate(['/book/confirmation'], {
            queryParams: {
              bookingId: booking.id,
              start: this.startsAt(),
              doctor: this.doctorName(),
            },
          });
        },
        error: (error: unknown) => {
          const apiError = error as ApiError;
          if (apiError?.code === 'slot_unavailable') {
            this.slotTaken.set(true);
            return;
          }
          this.error.set(this.messageFor(apiError));
        },
      });
  }

  private messageFor(error: ApiError): string {
    if (error?.code === 'booking_limit_reached') {
      return 'You already have the maximum number of upcoming appointments. Cancel one before booking another.';
    }
    if (error?.status === 429 && error.code === 'booking_rate_limited') {
      return `Too many booking attempts. Try again in ${error.retryAfterSeconds ?? 60} seconds.`;
    }
    if (error?.code === 'slot_not_found') return 'That slot no longer exists. Choose another time.';
    if (error?.code === 'booking_time_conflict') return 'You already have an appointment at this time. Choose another slot.';
    if (error?.code === 'patient_not_found') return 'Your profile could not be found. Sign in again.';
    if (error?.kind === 'network') return 'Could not reach the booking service. Check your connection and try again.';
    return 'The booking could not be confirmed. Try again.';
  }
}
