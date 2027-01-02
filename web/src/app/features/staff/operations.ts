import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { finalize, forkJoin } from 'rxjs';
import { ClinicApi, toApiError } from '../../core/api/clinic-api';
import { isServiceUnavailable } from '../../core/api/service-errors';
import type {
  BookingArchiveJobResponse,
  DeadLetterResponse,
  PaymentCancellationIntentResponse,
  PaymentWebhookDeadLetterResponse,
} from '../../core/api/generated/models';
import { ServiceUnavailableAlert } from '../../shared/service-unavailable-alert';
import { createSkeletonLoading } from '../../shared/skeleton-loading';

type QueueTab = 'archive' | 'dead' | 'webhook' | 'intents';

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
  readonly activeTab = signal<QueueTab>('dead');
  readonly archiveJobs = signal<BookingArchiveJobResponse[]>([]);
  readonly outboxDeadLetters = signal<DeadLetterResponse[]>([]);
  readonly webhookDeadLetters = signal<PaymentWebhookDeadLetterResponse[]>([]);
  readonly cancellationIntents = signal<PaymentCancellationIntentResponse[]>([]);
  private readonly skeleton = createSkeletonLoading(() => {
    switch (this.activeTab()) {
      case 'archive':
        return this.archiveJobs().length === 0;
      case 'dead':
        return this.outboxDeadLetters().length === 0;
      case 'webhook':
        return this.webhookDeadLetters().length === 0;
      case 'intents':
        return this.cancellationIntents().length === 0;
    }
  });
  readonly loading = this.skeleton.loading;
  readonly skeletonVisible = this.skeleton.visible;
  readonly busy = signal(false);
  readonly busyId = signal<string | null>(null);
  readonly error = signal<string | null>(null);
  readonly actionError = signal<string | null>(null);
  readonly unavailable = signal(false);

  readonly archiveCount = computed(() => this.archiveJobs().length);
  readonly deadCount = computed(() => this.outboxDeadLetters().length);
  readonly webhookCount = computed(() => this.webhookDeadLetters().length);
  readonly intentsCount = computed(() => this.cancellationIntents().length);
  readonly busyAny = computed(() => this.busy() || this.busyId() !== null);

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
    this.skeleton.start();
    this.error.set(null);
    this.unavailable.set(false);
    forkJoin({
      archive: this.api.listBookingArchiveJobs({ pageSize: 100 }),
      outbox: this.api.listOutboxDeadLetters({ pageSize: 100 }),
      webhooks: this.api.listPaymentWebhookDeadLetters({ pageSize: 100 }),
      intents: this.api.listPaymentCancellationIntents({ pageSize: 100 }),
    })
      .pipe(finalize(() => this.skeleton.stop()))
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

  startArchive(): void {
    if (this.busyAny()) return;
    this.busy.set(true);
    this.actionError.set(null);
    this.api
      .startBookingArchive()
      .pipe(finalize(() => this.busy.set(false)))
      .subscribe({
        next: () => this.load(),
        error: () => this.actionError.set('Could not start the archive job. Try again.'),
      });
  }

  replayOutbox(letter: DeadLetterResponse): void {
    this.runAction(letter.id, this.api.replayOutboxDeadLetter(letter.id), 'Could not replay the message. Try again.');
  }

  replayWebhook(letter: PaymentWebhookDeadLetterResponse): void {
    this.runAction(letter.id, this.api.replayPaymentWebhookDeadLetter(letter.id), 'Could not replay the webhook. Try again.');
  }

  replayIntent(intent: PaymentCancellationIntentResponse): void {
    this.runAction(intent.id, this.api.replayCancellationIntent(intent.id), 'Could not replay the cancellation intent. Try again.');
  }

  private runAction(id: string, action: import('rxjs').Observable<void>, failure: string): void {
    if (this.busyAny()) return;
    this.busyId.set(id);
    this.actionError.set(null);
    action.pipe(finalize(() => this.busyId.set(null))).subscribe({
      next: () => this.load(),
      error: (error: unknown) => {
        const apiError = toApiError(error);
        this.actionError.set(apiError.code === 'not_found' ? 'That item no longer exists.' : failure);
      },
    });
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
