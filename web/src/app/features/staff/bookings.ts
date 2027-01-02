import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { finalize } from 'rxjs';
import { ClinicApi, toApiError } from '../../core/api/clinic-api';
import { isServiceUnavailable } from '../../core/api/service-errors';
import type { BookingListItemResponse } from '../../core/api/generated/models';
import { formatClinicDate, formatClinicTime } from '../../shared/patient-format';
import { ServiceUnavailableAlert } from '../../shared/service-unavailable-alert';
import { createSkeletonLoading } from '../../shared/skeleton-loading';

interface BookingView {
  booking: BookingListItemResponse;
  upcoming: boolean;
}

interface BookingDay {
  label: string;
  items: BookingView[];
}

@Component({
  selector: 'app-staff-bookings',
  imports: [ServiceUnavailableAlert],
  templateUrl: './bookings.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Bookings implements OnInit {
  private readonly api = inject(ClinicApi);
  readonly items = signal<BookingView[]>([]);
  private readonly skeleton = createSkeletonLoading(() => this.items().length === 0);
  readonly loading = this.skeleton.loading;
  readonly skeletonVisible = this.skeleton.visible;
  readonly error = signal<string | null>(null);
  readonly unavailable = signal(false);
  readonly page = signal(1);
  readonly total = signal(0);
  readonly totalPages = signal(1);
  readonly pageSize = 10;
  readonly formatClinicTime = formatClinicTime;

  readonly days = computed<BookingDay[]>(() => {
    const groups = new Map<string, BookingDay>();
    for (const item of this.items()) {
      const label = formatClinicDate(item.booking.slotStartsAtUtc);
      const group = groups.get(label) ?? { label, items: [] };
      group.items.push(item);
      groups.set(label, group);
    }
    return [...groups.values()];
  });

  ngOnInit(): void {
    this.load();
  }

  load(): void {
    this.skeleton.start();
    this.error.set(null);
    this.unavailable.set(false);
    this.api
      .listBookings({ page: this.page(), pageSize: this.pageSize })
      .pipe(finalize(() => this.skeleton.stop()))
      .subscribe({
        next: (result) => {
          const now = Date.now();
          this.items.set(
            result.items.map((booking) => ({
              booking,
              upcoming: new Date(booking.slotStartsAtUtc).getTime() >= now,
            })),
          );
          this.total.set(Number(result.total));
          this.totalPages.set(Math.max(1, Math.ceil(Number(result.total) / Number(result.pageSize))));
        },
        error: (error: unknown) => {
          const apiError = toApiError(error);
          this.unavailable.set(isServiceUnavailable(error));
          this.error.set(
            this.unavailable()
              ? 'The service is still waking up. Try again.'
              : apiError.kind === 'network'
                ? 'Check your connection and try again.'
                : 'Could not load bookings. Try again.',
          );
        },
      });
  }

  go(page: number): void {
    this.page.set(page);
    this.load();
  }
}
