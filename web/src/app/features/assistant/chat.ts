import { ChangeDetectionStrategy, Component, ElementRef, effect, inject, signal, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { finalize } from 'rxjs';
import { ApiError, ClinicApi } from '../../core/api/clinic-api';
import { SERVICE_UNAVAILABLE_MESSAGE } from '../../core/api/service-errors';
import { formatAssistantReply, formatRetryWait } from '../../shared/patient-format';

interface ChatMessage {
  role: 'assistant' | 'user';
  text: string;
  fallback?: boolean;
}

const FALLBACK = "I couldn't find that. Try services, hours or open slots.";


@Component({
  selector: 'app-chat',
  imports: [FormsModule],
  templateUrl: './chat.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Chat {
  private readonly api = inject(ClinicApi);

  readonly messages = signal<ChatMessage[]>([]);
  readonly draft = signal('');
  readonly sending = signal(false);
  readonly sendError = signal<string | null>(null);
  readonly maxLength = 2000;
  private failedMessage: string | null = null;
  private readonly chatLog = viewChild<ElementRef<HTMLElement>>('chatLog');

  constructor() {
    effect(() => {
      this.messages();
      this.sending();
      const element = this.chatLog()?.nativeElement;
      if (element) queueMicrotask(() => (element.scrollTop = element.scrollHeight));
    });
  }

  send(text = this.draft()): void {
    const message = text.trim();
    if (!message || message.length > this.maxLength || this.sending()) return;
    this.messages.update((items) => [...items, { role: 'user', text: message }]);
    this.draft.set('');
    this.sendError.set(null);
    this.failedMessage = null;
    this.sending.set(true);
    this.api
      .sendAssistantMessage(message)
      .pipe(finalize(() => this.sending.set(false)))
      .subscribe({
        next: (response) => {
          this.messages.update((items) => [
            ...items,
            {
              role: 'assistant',
              text: response.reply ? formatAssistantReply(response.reply) : FALLBACK,
              fallback: response.fallback,
            },
          ]);
        },
        error: (error: unknown) => {
          const apiError = error as ApiError;
          this.failedMessage = message;
          this.sendError.set(this.messageFor(apiError));
        },
      });
  }

  retry(): void {
    if (!this.failedMessage || this.sending()) return;
    const message = this.failedMessage;
    const items = this.messages();
    if (items.length > 0 && items[items.length - 1].role === 'user') this.messages.set(items.slice(0, -1));
    this.failedMessage = null;
    this.sendError.set(null);
    this.send(message);
  }

  onKeydown(event: KeyboardEvent): void {
    if (event.key === 'Enter' && !event.shiftKey) {
      event.preventDefault();
      this.send();
    }
  }

  private messageFor(error: ApiError): string {
    if (error?.code === 'assistant_budget_exhausted') {
      return `The assistant has reached its daily limit. Try again in ${formatRetryWait(error.retryAfterSeconds)}.`;
    }
    if (error?.code === 'assistant_rate_limited') {
      return `Slow down a moment. Try again in ${formatRetryWait(error.retryAfterSeconds)}.`;
    }
    if (error?.code === 'message_rejected') return 'That message was blocked. Ask about services, hours or open slots.';
    if (error?.code === 'invalid_message') return 'Enter a message under 2,000 characters.';
    if (error?.kind === 'network') return 'Check your connection and try again.';
    if (error?.code === 'upstream_unavailable') return SERVICE_UNAVAILABLE_MESSAGE;
    return 'The assistant is unavailable right now. Try again shortly.';
  }
}
