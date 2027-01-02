import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { ApiError, ClinicApi } from '../../core/api/clinic-api';
import { isServiceUnavailable } from '../../core/api/service-errors';
import type { BookingListItemResponse, PaymentResponse } from '../../core/api/generated/models';
import {
  bookingReference,
  formatClinicDate,
  formatClinicTime,
  formatMoney,
} from '../../shared/patient-format';
import { ServiceUnavailableAlert } from '../../shared/service-unavailable-alert';
import { createSkeletonLoading } from '../../shared/skeleton-loading';

@Component({
  selector: 'app-payment-status',
  imports: [RouterLink, ServiceUnavailableAlert],
  templateUrl: './payment-status.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PaymentStatus implements OnInit {
  private readonly api = inject(ClinicApi);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);

  readonly payment = signal<PaymentResponse | null>(null);
  readonly booking = signal<BookingListItemResponse | null>(null);
  private readonly skeleton = createSkeletonLoading(() => !this.payment());
  readonly loading = this.skeleton.loading;
  readonly skeletonVisible = this.skeleton.visible;
  readonly refreshing = signal(false);
  readonly error = signal<string | null>(null);
  readonly unavailable = signal(false);
  readonly refreshError = signal<string | null>(null);
  readonly missing = signal(false);

  readonly formatClinicDate = formatClinicDate;
  readonly formatClinicTime = formatClinicTime;
  readonly formatMoney = formatMoney;
  readonly reference = bookingReference;

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.skeleton.start();
    this.error.set(null);
    this.unavailable.set(false);
    const query = this.route.snapshot.queryParamMap;
    const bookingId = query.get('bookingId');
    let checkPending = false;
    const paymentId =
      query.get('paymentId') ?? sessionStorage.getItem('clinicq.pendingPaymentId') ?? '';
    try {
      const bookings = await this.firstValue(this.api.listBookings({ pageSize: 100 }));
      let resolvedBooking = bookingId
        ? bookings.items.find((item) => item.id === bookingId) ?? null
        : null;
      let resolvedPayment: PaymentResponse | null = null;
      if (paymentId) {
        try {
          resolvedPayment = await this.firstValue(this.api.getPayment(paymentId));
        } catch {
          resolvedPayment = null;
        }
        if (resolvedPayment && bookingId && resolvedPayment.bookingId !== bookingId)
          resolvedPayment = null;
      }
      if (!resolvedPayment) {
        const payments = await this.firstValue(this.api.listPayments({ pageSize: 100 }));
        const candidates = payments.items
          .filter((item) => !bookingId || item.bookingId === bookingId)
          .sort(
            (a, b) =>
              new Date(b.createdAtUtc).getTime() - new Date(a.createdAtUtc).getTime(),
          );
        resolvedPayment = candidates[0] ?? null;
      }
      if (resolvedPayment && !resolvedBooking) {
        resolvedBooking =
          bookings.items.find((item) => item.id === resolvedPayment!.bookingId) ?? null;
      }
      this.booking.set(resolvedBooking);
      this.payment.set(resolvedPayment);
      this.missing.set(!resolvedPayment);
      checkPending = resolvedPayment?.status === 'pending';
    } catch (error) {
      this.unavailable.set(isServiceUnavailable(error));
      this.error.set(this.messageFor(error as ApiError));
    } finally {
      this.skeleton.stop();
      if (checkPending) this.refreshStatus();
    }
  }

  refreshStatus(): void {
    const payment = this.payment();
    if (!payment || this.refreshing()) return;
    this.refreshing.set(true);
    this.refreshError.set(null);
    this.api
      .confirmPayment(payment.id)
      .pipe(finalize(() => this.refreshing.set(false)))
      .subscribe({
        next: (updated) => this.payment.set(updated),
        error: (error: unknown) => {
          const apiError = error as ApiError;
          if (apiError?.code === 'payment_provider_unconfigured' || apiError?.status === 503) {
            this.refreshError.set('The payment provider is not reachable right now. Try again shortly.');
            return;
          }
          this.refreshError.set('Could not confirm the payment yet. Try again shortly.');
        },
      });
  }

  retryPayment(): void {
    const payment = this.payment();
    if (!payment) return;
    void this.router.navigate(['/checkout'], { queryParams: { bookingId: payment.bookingId } });
  }

  private firstValue<T>(observable: import('rxjs').Observable<T>): Promise<T> {
    return new Promise((resolve, reject) => {
      observable.subscribe({ next: resolve, error: reject });
    });
  }

  private messageFor(error: ApiError): string {
    if (error?.kind === 'network') return 'Check your connection and try again.';
    return 'The payment service did not respond. Try again in a moment.';
  }
}
