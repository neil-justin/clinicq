import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { ClinicApi, toApiError } from '../../core/api/clinic-api';
import { SERVICE_UNAVAILABLE_MESSAGE } from '../../core/api/service-errors';
import { passwordsMatch } from './password-match';

@Component({
  selector: 'app-reset-password',
  imports: [ReactiveFormsModule, RouterLink],
  templateUrl: './reset-password.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ResetPassword {
  readonly year = new Date().getFullYear();
  private readonly fb = inject(FormBuilder);
  private readonly api = inject(ClinicApi);
  private readonly route = inject(ActivatedRoute);

  readonly token = this.route.snapshot.queryParamMap.get('token')?.trim() ?? '';
  readonly form = this.fb.nonNullable.group(
    {
      password: ['', [Validators.required, Validators.minLength(12), Validators.maxLength(256)]],
      confirmPassword: ['', [Validators.required]],
    },
    { validators: passwordsMatch },
  );
  readonly submitted = signal(false);
  readonly loading = signal(false);
  readonly success = signal(false);
  readonly linkInvalid = signal(!this.token);
  readonly errorMessage = signal<string | null>(null);

  submit(): void {
    this.submitted.set(true);
    this.form.markAllAsTouched();
    if (this.form.invalid || this.loading() || this.linkInvalid()) return;

    const { password } = this.form.getRawValue();
    this.loading.set(true);
    this.errorMessage.set(null);
    this.api
      .resetPassword(this.token, password)
      .pipe(finalize(() => this.loading.set(false)))
      .subscribe({
        next: () => this.success.set(true),
        error: (error: unknown) => {
          const apiError = toApiError(error);
          if (apiError.code === 'invalid_reset_token') {
            this.linkInvalid.set(true);
            this.errorMessage.set(
              'The reset link is invalid or has expired. Request a new link to continue.',
            );
            return;
          }
          this.errorMessage.set(
            apiError.code === 'invalid_password'
              ? 'Password must be between 12 and 256 characters.'
              : apiError.code === 'network_error'
                ? 'Check your connection and try again.'
                : apiError.code === 'upstream_unavailable'
                  ? SERVICE_UNAVAILABLE_MESSAGE
                  : 'Could not reset your password. Try again.',
          );
        },
      });
  }
}
