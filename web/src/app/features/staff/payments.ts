import { ChangeDetectionStrategy, Component, ElementRef, OnInit, ViewChild, computed, inject, signal } from '@angular/core';
import { finalize } from 'rxjs';
import { ClinicApi, toApiError } from '../../core/api/clinic-api';
import { isServiceUnavailable } from '../../core/api/service-errors';
import type { PaymentResponse } from '../../core/api/generated/models';
import { formatClinicDate, formatClinicTime, formatMoney } from '../../shared/patient-format';
import { ServiceUnavailableAlert } from '../../shared/service-unavailable-alert';

interface PaymentDay {
  label: string;
  items: PaymentResponse[];
}

@Component({
  selector: 'app-staff-payments',
  imports: [ServiceUnavailableAlert],
  templateUrl: './payments.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Payments implements OnInit {
  private readonly api = inject(ClinicApi);

  @ViewChild('refundDialog') refundDialog?: ElementRef<HTMLDialogElement>;
  readonly items = signal<PaymentResponse[]>([]);
  readonly loading = signal(true);
  readonly error = signal<string | null>(null);
  readonly unavailable = signal(false);
  readonly busyId = signal<string | null>(null);
  readonly refundTarget = signal<PaymentResponse | null>(null);
  readonly refunding = signal(false);
  readonly refundError = signal<string | null>(null);
  readonly busyAny = computed(() => this.busyId() !== null || this.refunding());
  readonly page = signal(1);
  readonly total = signal(0);
  readonly totalPages = signal(1);
  readonly pageSize = 10;
  readonly formatClinicDate = formatClinicDate;
  readonly formatClinicTime = formatClinicTime;
  readonly formatMoney = formatMoney;

  readonly days = computed<PaymentDay[]>(() => {
    const groups = new Map<string, PaymentDay>();
    for (const payment of this.items()) {
      const dateValue = payment.slotStartsAtUtc ?? payment.createdAtUtc;
      const label = formatClinicDate(dateValue);
      const group = groups.get(label) ?? { label, items: [] };
      group.items.push(payment);
      groups.set(label, group);
    }
    return [...groups.values()];
  });

  ngOnInit(): void {
    this.load();
  }

  statusLabel(status: string): string {
    return status.replace(/_/g, ' ').replace(/^\w/, (letter) => letter.toUpperCase());
  }

  refunded(payment: PaymentResponse): number {
    return Number(payment.refundedCentavos);
  }

  canRefund(payment: PaymentResponse): boolean {
    return (
      (payment.status === 'paid' || payment.status === 'partially_refunded') &&
      Number(payment.amountCentavos) - Number(payment.refundedCentavos) > 0
    );
  }

  slotLabel(payment: PaymentResponse): string {
    if (!payment.slotStartsAtUtc) return 'Slot time unavailable';
    return `Slot ${formatClinicDate(payment.slotStartsAtUtc)}, ${formatClinicTime(payment.slotStartsAtUtc)}`;
  }

  load(): void {
    this.loading.set(true);
    this.error.set(null);
    this.unavailable.set(false);
    this.api
      .listPayments({ page: this.page(), pageSize: this.pageSize })
      .pipe(finalize(() => this.loading.set(false)))
      .subscribe({
        next: (result) => {
          this.items.set(result.items);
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
                : 'Could not load payments. Try again.',
          );
        },
      });
  }

  remaining(payment: PaymentResponse): number {
    return Math.max(0, Number(payment.amountCentavos) - Number(payment.refundedCentavos));
  }

  openRefund(payment: PaymentResponse): void {
    if (this.busyAny() || this.remaining(payment) <= 0) return;
    this.refundTarget.set(payment);
    this.refundError.set(null);
    this.refundDialog?.nativeElement.showModal();
  }

  cancelRefund(): void {
    if (this.refunding()) return;
    this.refundDialog?.nativeElement.close();
  }

  onRefundDialogClose(): void {
    this.refundTarget.set(null);
    this.refundError.set(null);
  }

  preventCloseWhileBusy(event: Event): void {
    if (this.refunding()) event.preventDefault();
  }

  confirmRefund(): void {
    const target = this.refundTarget();
    if (!target || this.refunding()) return;
    const remaining = this.remaining(target);
    if (remaining <= 0) return;
    this.busyId.set(target.id);
    this.refunding.set(true);
    this.refundError.set(null);
    this.api
      .refundPayment(target.id, remaining)
      .pipe(finalize(() => {
        this.refunding.set(false);
        this.busyId.set(null);
      }))
      .subscribe({
        next: () => {
          this.refundDialog?.nativeElement.close();
          this.refundTarget.set(null);
          this.refundError.set(null);
          this.load();
        },
        error: (error: unknown) => {
          const apiError = toApiError(error);
          this.refundError.set(
            apiError.code === 'payment_provider_unconfigured'
              ? 'The payment provider is not configured on this server.'
              : apiError.code === 'payment_not_refundable'
                ? 'This payment has no refundable balance.'
                : 'Could not refund the payment. Try again.',
          );
        },
      });
  }

  go(page: number): void {
    this.page.set(page);
    this.load();
  }
}
