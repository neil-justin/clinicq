import {
  AfterViewInit,
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  inject,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { GoogleIdentity } from '../../core/auth/google-identity';

@Component({
  selector: 'app-google-button',
  template: `
    @if (!configured) {
      <button type="button" class="button-secondary" disabled>Continue with Google</button>
      <p class="field-hint">Google sign-in is not configured for this environment.</p>
    } @else {
      <div
        #container
        class="google-button"
        [attr.aria-busy]="loading()"
        [attr.aria-label]="loading() ? 'Loading Google sign-in' : 'Continue with Google'"
      ></div>
      @if (loadFailed()) {
        <div class="form-error" role="alert">
          <p>Google sign-in could not load. Check your connection and try again.</p>
        </div>
      }
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class GoogleButton implements AfterViewInit {
  private readonly google = inject(GoogleIdentity);
  readonly credential = output<string>();
  readonly configured = this.google.configured;
  readonly loading = signal(false);
  readonly loadFailed = signal(false);
  private readonly container = viewChild<ElementRef<HTMLElement>>('container');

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
