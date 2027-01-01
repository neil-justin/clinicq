import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { ApiError, ClinicApi } from '../../core/api/clinic-api';
import { isServiceUnavailable } from '../../core/api/service-errors';
import { bookingReference, formatClinicDate, formatClinicTime } from '../../shared/patient-format';
import { ServiceUnavailableAlert } from '../../shared/service-unavailable-alert';

@Component({
  selector: 'app-booking-confirmation',
  imports: [RouterLink, ServiceUnavailableAlert],
  templateUrl: './confirmation.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class BookingConfirmation implements OnInit {
  private readonly api = inject(ClinicApi);
  private readonly route = inject(ActivatedRoute);

  readonly bookingId = signal('');
  readonly reference = signal('');
  readonly doctorName = signal('Clinic appointment');
  readonly startsAt = signal('');
  readonly bookingMissing = signal(false);
  readonly loading = signal(true);
  readonly error = signal<string | null>(null);
  readonly unavailable = signal(false);

  readonly formatClinicDate = formatClinicDate;
  readonly formatClinicTime = formatClinicTime;

  ngOnInit(): void {
    const params = this.route.snapshot.queryParamMap;
    const id = params.get('bookingId') ?? '';
    this.bookingId.set(id);
    this.reference.set(id ? bookingReference(id) : '');
    this.doctorName.set(params.get('doctor') ?? 'Clinic appointment');
    this.startsAt.set(params.get('start') ?? '');
    this.load();
  }

  load(): void {
    const id = this.bookingId();
    this.loading.set(true);
    this.bookingMissing.set(false);
    this.error.set(null);
    this.unavailable.set(false);
    if (!id) {
      this.loading.set(false);
      this.bookingMissing.set(true);
      return;
    }
    this.api.getBooking(id).subscribe({
      next: () => this.loading.set(false),
      error: (error: unknown) => {
        this.loading.set(false);
        if ((error as ApiError)?.code === 'booking_not_found') this.bookingMissing.set(true);
        else {
          this.unavailable.set(isServiceUnavailable(error));
          this.error.set('Could not load this booking. Check your connection and try again.');
        }
      },
    });
  }
}
