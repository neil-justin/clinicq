import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { finalize } from 'rxjs';
import { ApiError, ClinicApi } from '../../core/api/clinic-api';
import { addDays, clinicToday, toIsoDate } from '../../shared/patient-format';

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
  readonly suggestions = buildSuggestions();
  readonly maxLength = 2000;
  private failedMessage: string | null = null;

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
            { role: 'assistant', text: response.reply || FALLBACK, fallback: response.fallback },
          ]);
        },
        error: (error: unknown) => {
          const apiError = error as ApiError;
          this.failedMessage = message;
          this.messages.update((items) => [...items, { role: 'assistant', text: FALLBACK }]);
          this.sendError.set(this.messageFor(apiError));
        },
      });
  }

  useSuggestion(prompt: string): void {
    this.draft.set(prompt);
    this.send(prompt);
  }

  retry(): void {
    if (!this.failedMessage || this.sending()) return;
    const message = this.failedMessage;
    const items = this.messages();
    if (items.length >= 2) this.messages.set(items.slice(0, -2));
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
      return `The assistant has reached its limit. Try again in ${error.retryAfterSeconds ?? 60} seconds.`;
    }
    if (error?.code === 'message_rejected') return 'That message was blocked. Ask about services, hours or open slots.';
    if (error?.code === 'invalid_message') return 'Enter a message under 2,000 characters.';
    if (error?.kind === 'network') return 'Could not reach the assistant. Check your connection and try again.';
    return 'The assistant is unavailable right now. Try again shortly.';
  }
}

function buildSuggestions(): ReadonlyArray<{ label: string; prompt: string }> {
  const tomorrow = toIsoDate(addDays(clinicToday(), 1));
  return [
    { label: 'Find slots tomorrow', prompt: `Show open slots for ${tomorrow}` },
    { label: 'What should I bring?', prompt: 'What should I bring to my appointment?' },
    { label: 'Cancel or reschedule', prompt: 'What is the cancellation policy?' },
  ];
}
