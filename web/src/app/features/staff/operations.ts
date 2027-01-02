import { ChangeDetectionStrategy, Component, ElementRef, OnInit, ViewChild, computed, inject, signal } from '@angular/core';
import { Observable, finalize, forkJoin } from 'rxjs';
import { ClinicApi, toApiError } from '../../core/api/clinic-api';
import { isServiceUnavailable } from '../../core/api/service-errors';
import type {
  BookingArchiveJobResponse,
  DeadLetterResponse,
  PaymentCancellationIntentResponse,
  PaymentWebhookDeadLetterResponse,
} from '../../core/api/generated/models';
import { ServiceUnavailableAlert } from '../../shared/service-unavailable-alert';

type QueueTab = 'archive' | 'dead' | 'webhook' | 'intents';

type PendingOperation = {
  kind: 'archive' | 'outbox' | 'webhook' | 'intent';
  id?: string;
  title: string;
  copy: string;
  confirmLabel: string;
  failure?: string;
};

const SHORT_DATE_TIME = new Intl.DateTimeFormat('en-US', {
  timeZone: 'Asia/Manila',
  month: 'short',
  day: 'numeric',
  hour: '2-digit',
  minute: '2-digit',
  hourCycle: 'h23',
});

const MONTH_YEAR = new Intl.DateTimeFormat('en-US', {
  timeZone: 'UTC',
  month: 'long',
  year: 'numeric',
});

@Component({
  selector: 'app-staff-operations',
  imports: [ServiceUnavailableAlert],
  templateUrl: './operations.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Operations implements OnInit {
  private readonly api = inject(ClinicApi);

  @ViewChild('confirmDialog') confirmDialog?: ElementRef<HTMLDialogElement>;
  readonly activeTab = signal<QueueTab>('dead');
  readonly archiveJobs = signal<BookingArchiveJobResponse[]>([]);
  readonly outboxDeadLetters = signal<DeadLetterResponse[]>([]);
  readonly webhookDeadLetters = signal<PaymentWebhookDeadLetterResponse[]>([]);
  readonly cancellationIntents = signal<PaymentCancellationIntentResponse[]>([]);
  readonly loading = signal(true);
  readonly busy = signal(false);
  readonly busyId = signal<string | null>(null);
  readonly error = signal<string | null>(null);
  readonly actionError = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  readonly pending = signal<PendingOperation | null>(null);
  readonly dialogError = signal<string | null>(null);
  readonly unavailable = signal(false);

  readonly archiveCount = computed(() => this.archiveJobs().length);
  readonly deadCount = computed(() => this.outboxDeadLetters().length);
  readonly webhookCount = computed(() => this.webhookDeadLetters().length);
  readonly intentsCount = computed(() => this.cancellationIntents().length);
  readonly busyAny = computed(() => this.busy() || this.busyId() !== null);
  readonly archiveActive = computed(() =>
    this.archiveJobs().some((job) => job.status === 'pending' || job.status === 'running'),
  );
  readonly archiveDisabled = computed(() => this.busyAny() || this.archiveActive());

  ngOnInit(): void {
    this.load();
  }

  selectTab(tab: QueueTab): void {
    this.activeTab.set(tab);
    this.actionError.set(null);
  }

  onTabKeydown(event: KeyboardEvent, tab: QueueTab): void {
    if (event.key !== 'ArrowLeft' && event.key !== 'ArrowRight') return;
    event.preventDefault();
    const order: QueueTab[] = ['archive', 'dead', 'webhook', 'intents'];
    const step = event.key === 'ArrowRight' ? 1 : order.length - 1;
    const next = order[(order.indexOf(tab) + step) % order.length];
    this.selectTab(next);
    document.getElementById(`ops-tab-${next}`)?.focus();
  }

  load(): void {
    this.loading.set(true);
    this.error.set(null);
    this.unavailable.set(false);
    forkJoin({
      archive: this.api.listBookingArchiveJobs({ pageSize: 100 }),
      outbox: this.api.listOutboxDeadLetters({ pageSize: 100 }),
      webhooks: this.api.listPaymentWebhookDeadLetters({ pageSize: 100 }),
      intents: this.api.listPaymentCancellationIntents({ pageSize: 100 }),
    })
      .pipe(finalize(() => this.loading.set(false)))
      .subscribe({
        next: ({ archive, outbox, webhooks, intents }) => {
          this.archiveJobs.set(archive.items);
          this.outboxDeadLetters.set(outbox.items);
          this.webhookDeadLetters.set(webhooks.items);
          this.cancellationIntents.set(intents.items);
        },
        error: (error: unknown) => {
          this.unavailable.set(isServiceUnavailable(error));
          this.error.set(
            this.unavailable()
              ? 'The service is still waking up. Try again.'
              : toApiError(error).kind === 'network'
                ? 'Check your connection and try again.'
                : 'Could not load operations data. Try again.',
          );
        },
      });
  }

  openStartArchive(): void {
    if (this.archiveDisabled()) return;
    this.pending.set({
      kind: 'archive',
      title: 'Start booking archive?',
      copy: 'Enqueue archive jobs for every eligible old booking month. Archive jobs move detached booking partitions into the archive.',
      confirmLabel: 'Start archive',
    });
    this.openConfirm();
  }

  openReplayOutbox(letter: DeadLetterResponse): void {
    this.pending.set({
      kind: 'outbox',
      id: letter.id,
      title: 'Replay waitlist notification?',
      copy: `Replay the dead-lettered ${this.deadTitle(letter)} message (${this.shortId(letter.id)})? This may send the notification again.`,
      confirmLabel: 'Replay message',
      failure: 'Could not replay the message. Try again.',
    });
    this.openConfirm();
  }

  openReplayWebhook(letter: PaymentWebhookDeadLetterResponse): void {
    this.pending.set({
      kind: 'webhook',
      id: letter.id,
      title: 'Replay payment webhook?',
      copy: `Replay the dead-lettered ${this.webhookTitle(letter)} event (${this.shortId(letter.eventId)})? This reprocesses the payment event.`,
      confirmLabel: 'Replay webhook',
      failure: 'Could not replay the webhook. Try again.',
    });
    this.openConfirm();
  }

  openReplayIntent(intent: PaymentCancellationIntentResponse): void {
    this.pending.set({
      kind: 'intent',
      id: intent.id,
      title: 'Replay refund intent?',
      copy: `Replay the refund intent for payment ${this.shortId(intent.paymentId)}? This retries the refund.`,
      confirmLabel: 'Replay refund intent',
      failure: 'Could not replay the cancellation intent. Try again.',
    });
    this.openConfirm();
  }

  private openConfirm(): void {
    if (this.busyAny()) return;
    this.dialogError.set(null);
    this.confirmDialog?.nativeElement.showModal();
  }

  cancelConfirm(): void {
    if (this.busyAny()) return;
    this.confirmDialog?.nativeElement.close();
  }

  onConfirmClose(): void {
    this.pending.set(null);
    this.dialogError.set(null);
  }

  preventCloseWhileBusy(event: Event): void {
    if (this.busyAny()) event.preventDefault();
  }

  confirmPending(): void {
    const item = this.pending();
    if (!item || this.busyAny()) return;
    this.dialogError.set(null);
    this.actionError.set(null);
    this.notice.set(null);
    if (item.kind === 'archive') {
      this.busy.set(true);
      this.api
        .startBookingArchive()
        .pipe(finalize(() => this.busy.set(false)))
        .subscribe({
          next: (result) => {
            this.confirmDialog?.nativeElement.close();
            this.pending.set(null);
            this.notice.set(
              result.jobs.length > 0
                ? `${result.jobs.length} archive ${result.jobs.length === 1 ? 'job' : 'jobs'} queued.`
                : 'No booking months are due for archiving.',
            );
            this.load();
          },
          error: () => this.dialogError.set(item.failure ?? 'Could not start the archive job. Try again.'),
        });
      return;
    }
    const id = item.id!;
    this.busyId.set(id);
    this.replayAction(item.kind, id)
      .pipe(finalize(() => this.busyId.set(null)))
      .subscribe({
        next: () => {
          this.confirmDialog?.nativeElement.close();
          this.pending.set(null);
          this.load();
        },
        error: (error: unknown) => {
          const apiError = toApiError(error);
          this.dialogError.set(
            apiError.code === 'not_found' ? 'That item no longer exists.' : (item.failure ?? 'Could not replay the item. Try again.'),
          );
        },
      });
  }

  private replayAction(kind: PendingOperation['kind'], id: string): Observable<unknown> {
    switch (kind) {
      case 'outbox':
        return this.api.replayOutboxDeadLetter(id);
      case 'webhook':
        return this.api.replayPaymentWebhookDeadLetter(id);
      case 'intent':
        return this.api.replayCancellationIntent(id);
      default:
        throw new Error(`Unsupported replay kind: ${kind}`);
    }
  }

  archiveTitle(job: BookingArchiveJobResponse): string {
    return `${MONTH_YEAR.format(new Date(job.monthStartUtc))} archive`;
  }

  archivePercent(job: BookingArchiveJobResponse): number {
    const total = Number(job.totalRows);
    if (total <= 0) return 0;
    return Math.min(100, Math.round((Number(job.movedRows) / total) * 100));
  }

  statusLabel(status: string): string {
    return status.replace(/_/g, ' ').replace(/^\w/, (letter) => letter.toUpperCase());
  }

  shortDate(value: string | null): string {
    return value ? SHORT_DATE_TIME.format(new Date(value)) : '';
  }

  deadTitle(letter: DeadLetterResponse): string {
    return letter.type === 'waitlist.slot_opened' ? 'Waitlist notification' : letter.type;
  }

  webhookTitle(letter: PaymentWebhookDeadLetterResponse): string {
    return letter.eventType === 'payment.paid' ? 'Payment paid notification' : letter.eventType;
  }

  shortId(id: string): string {
    return `${id.slice(0, 8)}…${id.slice(-4)}`;
  }

  emptyTitle(): string {
    switch (this.activeTab()) {
      case 'archive':
        return 'No archive jobs';
      case 'dead':
        return 'No dead letters';
      case 'webhook':
        return 'No webhook dead letters';
      case 'intents':
        return 'No cancellation intents';
    }
  }
}
