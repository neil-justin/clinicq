import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { ClinicApi, toApiError } from '../../core/api/clinic-api';
import { SERVICE_UNAVAILABLE_MESSAGE } from '../../core/api/service-errors';

@Component({
  selector: 'app-forgot-password',
  imports: [ReactiveFormsModule, RouterLink],
  templateUrl: './forgot-password.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ForgotPassword {
  readonly year = new Date().getFullYear();
  private readonly fb = inject(FormBuilder);
  private readonly api = inject(ClinicApi);

  readonly form = this.fb.nonNullable.group({
    email: ['', [Validators.required, Validators.email]],
  });
  readonly submitted = signal(false);
  readonly loading = signal(false);
  readonly sent = signal(false);
  readonly errorMessage = signal<string | null>(null);

  submit(): void {
    this.submitted.set(true);
    this.form.markAllAsTouched();
    if (this.form.invalid || this.loading()) return;

    this.loading.set(true);
    this.errorMessage.set(null);
    this.api
      .forgotPassword(this.form.getRawValue().email.trim())
      .pipe(finalize(() => this.loading.set(false)))
      .subscribe({
        next: () => this.sent.set(true),
        error: (error: unknown) => {
          const apiError = toApiError(error);
          this.errorMessage.set(
            apiError.code === 'password_reset_rate_limited'
              ? `Too many requests. Try again in ${apiError.retryAfterSeconds ?? 900} seconds.`
              : apiError.code === 'invalid_email'
                ? 'Enter a valid email address.'
                : apiError.code === 'network_error'
                  ? 'Check your connection and try again.'
                  : apiError.code === 'upstream_unavailable'
                    ? SERVICE_UNAVAILABLE_MESSAGE
                    : 'Could not request a password reset. Try again.',
          );
        },
      });
  }
}
