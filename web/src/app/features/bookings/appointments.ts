import { ChangeDetectionStrategy, Component, ElementRef, OnInit, ViewChild, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { forkJoin } from 'rxjs';
import { finalize } from 'rxjs';
import { ApiError, ClinicApi } from '../../core/api/clinic-api';
import { isServiceUnavailable } from '../../core/api/service-errors';
import type {
  BookingListItemResponse,
  PaymentResponse,
} from '../../core/api/generated/models';
import {
  DEPOSIT_CENTAVOS,
  bookingReference,
  formatClinicDate,
  formatClinicTime,
  formatMoney,
} from '../../shared/patient-format';
import { ServiceUnavailableAlert } from '../../shared/service-unavailable-alert';
import { createSkeletonLoading } from '../../shared/skeleton-loading';

interface AppointmentView {
  booking: BookingListItemResponse;
  reference: string;
  upcoming: boolean;
  paid: boolean;
  depositDue: boolean;
}

@Component({
  selector: 'app-appointments',
  imports: [RouterLink, ServiceUnavailableAlert],
  templateUrl: './appointments.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Appointments implements OnInit {
  private readonly api = inject(ClinicApi);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);

  @ViewChild('cancelDialog') cancelDialog?: ElementRef<HTMLDialogElement>;

  readonly appointments = signal<AppointmentView[]>([]);
  readonly page = signal(1);
  readonly pageSize = 5;
  readonly total = signal(0);
  private readonly skeleton = createSkeletonLoading(() => this.appointments().length === 0);
  readonly loading = this.skeleton.loading;
  readonly skeletonVisible = this.skeleton.visible;
  readonly error = signal<string | null>(null);
  readonly unavailable = signal(false);
  readonly selected = signal<AppointmentView | null>(null);
  readonly cancelling = signal(false);
  readonly cancelError = signal<string | null>(null);
  readonly totalPages = computed(() => Math.max(1, Math.ceil(this.total() / this.pageSize)));

  readonly formatClinicDate = formatClinicDate;
  readonly formatClinicTime = formatClinicTime;
  readonly formatMoney = formatMoney;
  readonly deposit = formatMoney(DEPOSIT_CENTAVOS);

  ngOnInit(): void {
    const requested = Number(this.route.snapshot.queryParamMap.get('page') ?? '1');
    this.page.set(Number.isInteger(requested) && requested > 0 ? requested : 1);
    this.load();
  }

  load(): void {
    this.skeleton.start();
    this.error.set(null);
    this.unavailable.set(false);
    forkJoin({
      bookings: this.api.listBookings({ page: this.page(), pageSize: this.pageSize }),
      payments: this.api.listPayments({ pageSize: 100 }),
    })
      .pipe(finalize(() => this.skeleton.stop()))
      .subscribe({
        next: ({ bookings, payments }) => {
          const byBooking = latestPayments(payments.items);
          const now = Date.now();
          this.total.set(Number(bookings.total) || 0);
          this.appointments.set(
            bookings.items
              .map((booking) => {
                const payment = byBooking.get(booking.id);
                const paid = payment?.status === 'paid' || payment?.status === 'partially_refunded';
                const upcoming = new Date(booking.slotStartsAtUtc).getTime() > now;
                return {
                  booking,
                  reference: bookingReference(booking.id),
                  upcoming,
                  paid,
                    depositDue: upcoming && !paid,
                };
              })
              .sort((a, b) => {
                if (a.upcoming !== b.upcoming) return a.upcoming ? -1 : 1;
                const diff =
                  new Date(a.booking.slotStartsAtUtc).getTime() -
                  new Date(b.booking.slotStartsAtUtc).getTime();
                return a.upcoming ? diff : -diff;
              }),
          );
        },
        error: (error: unknown) => {
          this.appointments.set([]);
          this.unavailable.set(isServiceUnavailable(error));
          this.error.set(this.messageFor(error as ApiError));
        },
      });
  }

  goToPage(page: number): void {
    if (page < 1 || page > this.totalPages() || page === this.page()) return;
    this.page.set(page);
    void this.router.navigate([], {
      queryParams: { page: page > 1 ? page : null },
      queryParamsHandling: 'merge',
      replaceUrl: true,
    });
    this.load();
  }

  openCancel(appointment: AppointmentView): void {
    this.selected.set(appointment);
    this.cancelError.set(null);
    this.cancelDialog?.nativeElement.showModal();
  }

  closeCancel(): void {
    if (this.cancelling()) return;
    this.cancelDialog?.nativeElement.close();
  }

  onDialogClose(): void {
    this.selected.set(null);
    this.cancelError.set(null);
  }

  confirmCancel(): void {
    const selected = this.selected();
    if (!selected || this.cancelling()) return;
    this.cancelling.set(true);
    this.cancelError.set(null);
    this.api
      .cancelBooking(selected.booking.id)
      .pipe(finalize(() => this.cancelling.set(false)))
      .subscribe({
        next: () => {
          this.cancelDialog?.nativeElement.close();
          if (this.appointments().length === 1 && this.page() > 1) {
            this.page.update((page) => page - 1);
          }
          this.load();
        },
        error: (error: unknown) => {
          const apiError = error as ApiError;
          if (apiError?.code === 'booking_not_found') {
            this.cancelDialog?.nativeElement.close();
            this.load();
            return;
          }
          if (apiError?.status === 429) {
            this.cancelError.set(
              `Too many cancellations. Try again in ${apiError.retryAfterSeconds ?? 60} seconds.`,
            );
            return;
          }
          this.cancelError.set(
            apiError?.kind === 'network'
              ? 'Could not reach the clinic. Check your connection and try again.'
              : 'The appointment could not be cancelled. Try again.',
          );
        },
      });
  }

  private messageFor(error: ApiError): string {
    if (error?.kind === 'network') return 'Check your connection and try again.';
    if (error?.status === 429) return 'Too many requests. Wait a moment and try again.';
    return 'The schedule did not respond. Try again in a moment.';
  }
}

function latestPayments(payments: PaymentResponse[]): Map<string, PaymentResponse> {
  const byBooking = new Map<string, PaymentResponse>();
  const sorted = [...payments].sort(
    (a, b) => new Date(b.createdAtUtc).getTime() - new Date(a.createdAtUtc).getTime(),
  );
  for (const payment of sorted) {
    if (!byBooking.has(payment.bookingId)) byBooking.set(payment.bookingId, payment);
  }
  return byBooking;
}
