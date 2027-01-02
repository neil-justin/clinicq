import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { ClinicApi, toApiError } from '../../core/api/clinic-api';
import { SERVICE_UNAVAILABLE_MESSAGE } from '../../core/api/service-errors';

type VerificationState = 'idle' | 'verifying' | 'verified' | 'invalid';

@Component({
  selector: 'app-verify-email',
  imports: [ReactiveFormsModule, RouterLink],
  templateUrl: './verify-email.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VerifyEmail implements OnInit {
  readonly year = new Date().getFullYear();
  private readonly route = inject(ActivatedRoute);
  private readonly api = inject(ClinicApi);
  private readonly fb = inject(FormBuilder);

  readonly state = signal<VerificationState>('idle');
  readonly verifyMessage = signal<string | null>(null);
  readonly form = this.fb.nonNullable.group({
    email: ['', [Validators.required, Validators.email]],
  });
  readonly resendSubmitted = signal(false);
  readonly resending = signal(false);
  readonly resendMessage = signal<string | null>(null);
  readonly resendError = signal<string | null>(null);

  ngOnInit(): void {
    const token = this.route.snapshot.queryParamMap.get('token');
    if (token) this.verify(token);
  }

  verify(token: string): void {
    this.state.set('verifying');
    this.verifyMessage.set(null);
    this.api.verifyEmail(token).subscribe({
      next: () => this.state.set('verified'),
      error: (error: unknown) => {
        const apiError = toApiError(error);
        this.state.set('invalid');
        this.verifyMessage.set(
          apiError.code === 'invalid_verification_token'
            ? 'The verification link is invalid or has expired.'
            : apiError.code === 'network_error'
              ? 'Check your connection and try again.'
              : apiError.code === 'upstream_unavailable'
                ? SERVICE_UNAVAILABLE_MESSAGE
                : 'Could not verify this link. Request a new one below.',
        );
      },
    });
  }

  resend(): void {
    this.resendSubmitted.set(true);
    this.form.markAllAsTouched();
    if (this.form.invalid || this.resending()) return;

    this.resending.set(true);
    this.resendMessage.set(null);
    this.resendError.set(null);
    this.api
      .resendVerification(this.form.getRawValue().email.trim())
      .pipe(finalize(() => this.resending.set(false)))
      .subscribe({
        next: () =>
          this.resendMessage.set(
            'If that account still needs verification, a new link has been sent.',
          ),
        error: (error: unknown) => {
          const apiError = toApiError(error);
          this.resendError.set(
            apiError.code === 'verification_rate_limited'
              ? `Too many requests. Try again in ${apiError.retryAfterSeconds ?? 900} seconds.`
              : apiError.code === 'invalid_email'
                ? 'Enter a valid email address.'
                : 'Could not send a new link. Try again.',
          );
        },
      });
  }
}
