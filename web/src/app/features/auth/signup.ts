import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import {
  AbstractControl,
  FormBuilder,
  ReactiveFormsModule,
  ValidationErrors,
  Validators,
} from '@angular/forms';
import { RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { ClinicApi, toApiError } from '../../core/api/clinic-api';

function passwordsMatch(control: AbstractControl): ValidationErrors | null {
  const password = control.get('password')?.value;
  const confirmPassword = control.get('confirmPassword')?.value;
  return password && confirmPassword && password !== confirmPassword
    ? { passwordMismatch: true }
    : null;
}

@Component({
  selector: 'app-signup',
  imports: [ReactiveFormsModule, RouterLink],
  templateUrl: './signup.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Signup {
  private readonly fb = inject(FormBuilder);
  private readonly api = inject(ClinicApi);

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

  private messageFor(code: string): string {
    if (code === 'email_taken') return 'An account with that email already exists.';
    if (code === 'invalid_password') return 'Password must be between 12 and 256 characters.';
    if (code === 'invalid_email') return 'Enter a valid email address.';
    if (code === 'invalid_body') return 'Check your name, email and password.';
    if (code === 'network_error' || code === 'upstream_unavailable')
      return 'Could not reach the signup service. Check your connection and try again.';
    return 'Could not create your account. Try again.';
  }
}
