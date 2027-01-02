import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { ClinicApi, toApiError } from '../../core/api/clinic-api';
import { SERVICE_UNAVAILABLE_MESSAGE } from '../../core/api/service-errors';
import { passwordsMatch } from './password-match';

@Component({
  selector: 'app-accept-invite',
  imports: [ReactiveFormsModule, RouterLink],
  templateUrl: './accept-invite.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AcceptInvite {
  readonly year = new Date().getFullYear();
  private readonly fb = inject(FormBuilder);
  private readonly api = inject(ClinicApi);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);

  readonly token = this.route.snapshot.queryParamMap.get('token')?.trim() ?? '';
  readonly form = this.fb.nonNullable.group(
    {
      name: ['', [Validators.required, Validators.pattern(/\S/), Validators.maxLength(200)]],
      password: ['', [Validators.required, Validators.minLength(12), Validators.maxLength(256)]],
      confirmPassword: ['', [Validators.required]],
    },
    { validators: passwordsMatch },
  );
  readonly submitted = signal(false);
  readonly loading = signal(false);
  readonly linkInvalid = signal(!this.token);
  readonly errorMessage = signal<string | null>(null);

  submit(): void {
    this.submitted.set(true);
    this.form.markAllAsTouched();
    if (this.form.invalid || this.loading() || this.linkInvalid()) return;

    const { name, password } = this.form.getRawValue();
    this.loading.set(true);
    this.errorMessage.set(null);
    this.api
      .acceptInvitation(this.token, name.trim(), password)
      .pipe(finalize(() => this.loading.set(false)))
      .subscribe({
        next: () => {
          void this.router.navigate(['/login'], { queryParams: { notice: 'invite-accepted' } });
        },
        error: (error: unknown) => {
          const apiError = toApiError(error);
          if (apiError.code === 'invalid_invitation_token') {
            this.linkInvalid.set(true);
            this.errorMessage.set(
              'This invitation link is invalid or has expired. Ask an admin for a new invitation.',
            );
            return;
          }
          this.errorMessage.set(
            apiError.code === 'invalid_password'
              ? 'Password must be between 12 and 256 characters.'
              : apiError.code === 'invalid_body'
                ? 'Enter your name and a password between 12 and 256 characters.'
                : apiError.code === 'email_taken'
                  ? 'An account with that email already exists.'
                  : apiError.code === 'network_error'
                    ? 'Check your connection and try again.'
                    : apiError.code === 'upstream_unavailable' ||
                        apiError.code === 'service_not_ready'
                      ? SERVICE_UNAVAILABLE_MESSAGE
                      : 'Could not create your account. Try again.',
          );
        },
      });
  }
}
