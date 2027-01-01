import { ChangeDetectionStrategy, Component, OnDestroy, OnInit, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { ApiError, ClinicApi } from '../../core/api/clinic-api';
import { RUNTIME_CONFIG } from '../../core/config/runtime-config';
import { DEPOSIT_CENTAVOS, bookingReference, formatMoney } from '../../shared/patient-format';

@Component({
  selector: 'app-checkout',
  imports: [RouterLink],
  templateUrl: './checkout.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Checkout implements OnInit, OnDestroy {
  private readonly api = inject(ClinicApi);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  readonly paymentsSandbox = inject(RUNTIME_CONFIG).paymentsSandbox;

  readonly bookingId = signal('');
  readonly reference = signal('');
  readonly deposit = formatMoney(DEPOSIT_CENTAVOS);
  readonly starting = signal(false);
  readonly redirecting = signal(false);
  readonly blocked = signal(false);
  readonly error = signal<string | null>(null);
  readonly existingPayment = signal(false);

  private readonly onPageShow = (event: PageTransitionEvent): void => {
    if (!event.persisted) return;
    this.starting.set(false);
    this.redirecting.set(false);
  };

  ngOnInit(): void {
    window.addEventListener('pageshow', this.onPageShow);
    const id = this.route.snapshot.queryParamMap.get('bookingId') ?? '';
    this.bookingId.set(id);
    this.reference.set(id ? bookingReference(id) : '');
  }

  ngOnDestroy(): void {
    window.removeEventListener('pageshow', this.onPageShow);
  }

  continueToCheckout(): void {
    if (!this.bookingId() || this.starting()) return;
    this.starting.set(true);
    this.blocked.set(false);
    this.error.set(null);
    this.existingPayment.set(false);
    this.api
      .createPaymentCheckout(this.bookingId(), crypto.randomUUID())
      .pipe(finalize(() => {
        if (!this.redirecting()) this.starting.set(false);
      }))
      .subscribe({
        next: (payment) => this.followPayment(payment),
        error: (error: unknown) => {
          const apiError = error as ApiError;
          if (apiError?.code === 'payment_already_exists') {
            this.resumeExistingPayment();
            return;
          }
          if (
            apiError?.code === 'booking_not_active' ||
            apiError?.code === 'booking_not_found'
          ) {
            this.error.set('This appointment is no longer available to pay for. Check Appointments for its status.');
            return;
          }
          this.blocked.set(true);
        },
      });
  }

  private resumeExistingPayment(): void {
    this.starting.set(true);
    this.api
      .listPayments({ pageSize: 100 })
      .pipe(finalize(() => {
        if (!this.redirecting()) this.starting.set(false);
      }))
      .subscribe({
        next: ({ items }) => {
          const existing = items
            .filter(
              (payment) =>
                payment.bookingId === this.bookingId() &&
                payment.status !== 'failed' &&
                payment.status !== 'expired',
            )
            .sort(
              (a, b) =>
                new Date(b.createdAtUtc).getTime() - new Date(a.createdAtUtc).getTime(),
            )[0];
          if (!existing) {
            this.existingPayment.set(true);
            return;
          }
          this.followPayment(existing);
        },
        error: () => this.existingPayment.set(true),
      });
  }

  private followPayment(payment: { id: string; checkoutUrl: string | null }): void {
    sessionStorage.setItem('clinicq.pendingPaymentId', payment.id);
    if (
      !payment.checkoutUrl ||
      new URL(payment.checkoutUrl, window.location.origin).hostname.endsWith('.fake.test')
    ) {
      void this.router.navigate(['/checkout/return'], {
        queryParams: { paymentId: payment.id },
      });
      return;
    }
    this.redirecting.set(true);
    this.starting.set(true);
    window.setTimeout(() => window.location.assign(payment.checkoutUrl!), 50);
  }
}
