import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { ClinicApi, toApiError } from '../../core/api/clinic-api';
import { SERVICE_UNAVAILABLE_MESSAGE } from '../../core/api/service-errors';
import { AuthSession } from '../../core/auth/auth-session';
import { postLoginDestination } from '../../core/auth/return-url';
import { GoogleButton } from './google-button';
import { passwordsMatch } from './password-match';

@Component({
  selector: 'app-signup',
  imports: [ReactiveFormsModule, RouterLink, GoogleButton],
  templateUrl: './signup.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Signup {
  readonly year = new Date().getFullYear();
  private readonly fb = inject(FormBuilder);
  private readonly api = inject(ClinicApi);
  private readonly session = inject(AuthSession);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly returnUrl = this.route.snapshot.queryParamMap.get('returnUrl');

  readonly form = this.fb.nonNullable.group(
    {
      name: ['', [Validators.required, Validators.pattern(/\S/), Validators.maxLength(200)]],
      email: ['', [Validators.required, Validators.email]],
      password: ['', [Validators.required, Validators.minLength(12), Validators.maxLength(256)]],
      confirmPassword: ['', [Validators.required]],
    },
    { validators: passwordsMatch },
  );
  readonly loading = signal(false);
  readonly googleLoading = signal(false);
  readonly submitted = signal(false);
  readonly success = signal(false);
  readonly errorCode = signal<string | null>(null);
  readonly errorMessage = signal<string | null>(null);

  submit(): void {
    this.submitted.set(true);
    this.form.markAllAsTouched();
    if (this.form.invalid || this.loading()) return;

    const { name, email, password } = this.form.getRawValue();
    this.loading.set(true);
    this.errorCode.set(null);
    this.errorMessage.set(null);
    this.api
      .signup({ name: name.trim(), email: email.trim(), password })
      .pipe(finalize(() => this.loading.set(false)))
      .subscribe({
        next: () => this.success.set(true),
        error: (error: unknown) => {
          const apiError = toApiError(error);
          this.errorCode.set(apiError.code);
          this.errorMessage.set(this.messageFor(apiError.code));
        },
      });
  }

  googleSignUp(idToken: string): void {
    if (this.loading()) return;
    this.loading.set(true);
    this.googleLoading.set(true);
    this.errorCode.set(null);
    this.errorMessage.set(null);
    this.session
      .googleSignIn(idToken)
      .pipe(finalize(() => {
        this.loading.set(false);
        this.googleLoading.set(false);
      }))
      .subscribe({
        next: (session) => {
          void this.router.navigateByUrl(postLoginDestination(this.returnUrl, session.role));
        },
        error: (error: unknown) => {
          const apiError = toApiError(error);
          this.errorCode.set(apiError.code);
          this.errorMessage.set(this.messageFor(apiError.code, apiError.retryAfterSeconds));
        },
      });
  }

  private messageFor(code: string, retryAfterSeconds: number | null = null): string {
    if (code === 'email_taken') return 'An account with that email already exists.';
    if (code === 'email_not_verified')
      return 'Verify the existing account before linking Google sign-in.';
    if (code === 'account_conflict') return 'This Google account could not be linked. Try again.';
    if (code === 'invalid_google_token') return 'Google sign-in could not be verified. Try again.';
    if (code === 'google_signin_unavailable')
      return 'Google sign-in is temporarily unavailable. Try again.';
    if (code === 'google_login_rate_limited')
      return `Too many Google sign-in attempts. Try again in ${retryAfterSeconds ?? 60} seconds.`;
    if (code === 'invalid_password') return 'Password must be between 12 and 256 characters.';
    if (code === 'invalid_email') return 'Enter a valid email address.';
    if (code === 'invalid_body') return 'Check your name, email and password.';
    if (code === 'network_error') return 'Check your connection and try again.';
    if (code === 'upstream_unavailable' || code === 'service_not_ready')
      return SERVICE_UNAVAILABLE_MESSAGE;
    return 'Could not create your account. Try again.';
  }
}
