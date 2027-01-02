import {
  AfterViewInit,
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { GoogleIdentity } from '../../core/auth/google-identity';

@Component({
  selector: 'app-google-button',
  template: `
    @if (configured) {
      <div class="google-signin" [class.is-busy]="busy()" [class.is-disabled]="disabled()">
        <div class="button-google google-visual" aria-hidden="true">
          <svg viewBox="0 0 24 24">
            <path
              fill="#4285F4"
              d="M21.6 12.2c0-.7-.1-1.4-.2-2H12v3.9h5.4a4.7 4.7 0 0 1-2 3v2.5h3.2c1.9-1.7 3-4.3 3-7.4Z"
            />
            <path
              fill="#34A853"
              d="M12 22c2.7 0 4.9-.9 6.6-2.4l-3.2-2.5c-.9.6-2 1-3.4 1-2.6 0-4.8-1.8-5.6-4.2H3.1v2.6A10 10 0 0 0 12 22Z"
            />
            <path fill="#FBBC05" d="M6.4 13.9a6 6 0 0 1 0-3.8V7.5H3.1a10 10 0 0 0 0 9l3.3-2.6Z" />
            <path
              fill="#EA4335"
              d="M12 6c1.5 0 2.8.5 3.8 1.5l2.9-2.9A10 10 0 0 0 3.1 7.5l3.3 2.6C7.2 7.8 9.4 6 12 6Z"
            />
          </svg>
          <span>{{ busy() ? 'Signing in…' : 'Continue with Google' }}</span>
        </div>
        <div
          #gisOverlay
          class="google-overlay"
          [attr.aria-busy]="busy() || disabled() || loading()"
          [attr.aria-label]="busy() ? 'Signing in' : loading() ? 'Loading Google sign-in' : 'Continue with Google'"
          [attr.inert]="busy() || disabled() ? '' : null"
        ></div>
      </div>
      @if (loadFailed()) {
        <div class="form-error" role="alert">
          <p>Google sign-in could not load. Check your connection and try again.</p>
        </div>
      }
    } @else {
      <button type="button" class="button-google" disabled>
        <svg viewBox="0 0 24 24" aria-hidden="true">
          <path
            fill="#4285F4"
            d="M21.6 12.2c0-.7-.1-1.4-.2-2H12v3.9h5.4a4.7 4.7 0 0 1-2 3v2.5h3.2c1.9-1.7 3-4.3 3-7.4Z"
          />
          <path
            fill="#34A853"
            d="M12 22c2.7 0 4.9-.9 6.6-2.4l-3.2-2.5c-.9.6-2 1-3.4 1-2.6 0-4.8-1.8-5.6-4.2H3.1v2.6A10 10 0 0 0 12 22Z"
          />
          <path fill="#FBBC05" d="M6.4 13.9a6 6 0 0 1 0-3.8V7.5H3.1a10 10 0 0 0 0 9l3.3-2.6Z" />
          <path
            fill="#EA4335"
            d="M12 6c1.5 0 2.8.5 3.8 1.5l2.9-2.9A10 10 0 0 0 3.1 7.5l3.3 2.6C7.2 7.8 9.4 6 12 6Z"
          />
        </svg>
        <span>Continue with Google</span>
      </button>
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class GoogleButton implements AfterViewInit {
  private readonly google = inject(GoogleIdentity);
  readonly credential = output<string>();
  readonly busy = input(false);
  readonly disabled = input(false);
  readonly configured = this.google.configured;
  readonly loading = signal(false);
  readonly loadFailed = signal(false);
  private readonly container = viewChild<ElementRef<HTMLElement>>('gisOverlay');

  ngAfterViewInit(): void {
    const element = this.container()?.nativeElement;
    if (!this.configured || !element) return;
    this.loading.set(true);
    this.loadFailed.set(false);
    this.google
      .render(element, (token) => this.credential.emit(token))
      .then(
        () => undefined,
        () => this.loadFailed.set(true),
      )
      .finally(() => this.loading.set(false));
  }
}
