import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { toApiError } from '../../core/api/clinic-api';
import { SERVICE_UNAVAILABLE_MESSAGE } from '../../core/api/service-errors';
import { AuthSession } from '../../core/auth/auth-session';
import { postLoginDestination } from '../../core/auth/return-url';
import { GoogleButton } from './google-button';

@Component({
  selector: 'app-login',
  imports: [ReactiveFormsModule, RouterLink, GoogleButton],
  templateUrl: './login.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Login {
  readonly year = new Date().getFullYear();
  private readonly fb = inject(FormBuilder);
  private readonly session = inject(AuthSession);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly returnUrl = this.route.snapshot.queryParamMap.get('returnUrl');
  readonly notice = this.route.snapshot.queryParamMap.get('notice');

  readonly form = this.fb.nonNullable.group({
    email: ['', [Validators.required, Validators.email]],
    password: ['', [Validators.required]],
  });
  readonly loading = signal(false);
  readonly googleLoading = signal(false);
  readonly showPassword = signal(false);
  readonly errorCode = signal<string | null>(null);
  readonly errorMessage = signal<string | null>(null);
  readonly errorDetail = signal<string | null>(null);
  readonly submitted = signal(false);

  submit(): void {
    this.submitted.set(true);
    this.form.markAllAsTouched();
    if (this.form.invalid || this.loading()) return;

    const { email, password } = this.form.getRawValue();
    this.loading.set(true);
    this.errorCode.set(null);
    this.errorMessage.set(null);
    this.errorDetail.set(null);
    this.session
      .login({ email: email.trim(), password })
      .pipe(finalize(() => this.loading.set(false)))
      .subscribe({
        next: (session) => {
          const destination = postLoginDestination(this.returnUrl, session.role);
          void this.router.navigateByUrl(destination);
        },
        error: (error: unknown) => {
          const apiError = toApiError(error);
          this.errorCode.set(apiError.code);
          this.errorMessage.set(this.messageFor(apiError.code, apiError.retryAfterSeconds));
          this.errorDetail.set(apiError.detail);
        },
      });
  }

  googleSignIn(idToken: string): void {
    if (this.loading()) return;
    this.loading.set(true);
    this.googleLoading.set(true);
    this.errorCode.set(null);
    this.errorMessage.set(null);
    this.errorDetail.set(null);
    this.session
      .googleSignIn(idToken)
      .pipe(finalize(() => {
        this.loading.set(false);
        this.googleLoading.set(false);
      }))
      .subscribe({
        next: (session) => {
          const destination = postLoginDestination(this.returnUrl, session.role);
          void this.router.navigateByUrl(destination);
        },
        error: (error: unknown) => {
          const apiError = toApiError(error);
          this.errorCode.set(apiError.code);
          this.errorMessage.set(this.messageFor(apiError.code, apiError.retryAfterSeconds));
          this.errorDetail.set(apiError.detail);
        },
      });
  }

  private messageFor(code: string, retryAfterSeconds: number | null): string {
    if (code === 'invalid_credentials') return 'Email or password is incorrect.';
    if (code === 'email_not_verified') return 'Verify your email before signing in.';
    if (code === 'login_rate_limited')
      return `Too many sign-in attempts. Try again in ${retryAfterSeconds ?? 60} seconds.`;
    if (code === 'google_login_rate_limited')
      return `Too many Google sign-in attempts. Try again in ${retryAfterSeconds ?? 60} seconds.`;
    if (code === 'invalid_google_token') return 'Google sign-in could not be verified. Try again.';
    if (code === 'google_signin_unavailable')
      return 'Google sign-in is temporarily unavailable. Try again.';
    if (code === 'account_conflict') return 'This Google account could not be linked. Try again.';
    if (code === 'invalid_body') return 'Enter your email and password.';
    if (code === 'network_error') return 'Check your connection and try again.';
    if (code === 'upstream_unavailable' || code === 'service_not_ready')
      return SERVICE_UNAVAILABLE_MESSAGE;
    return 'Sign in failed. Try again.';
  }
}
