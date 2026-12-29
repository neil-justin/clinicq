import { AbstractControl, ValidationErrors } from '@angular/forms';

/** Form-group validator requiring password and confirmPassword to match. */
export function passwordsMatch(control: AbstractControl): ValidationErrors | null {
  const password = control.get('password')?.value;
  const confirmPassword = control.get('confirmPassword')?.value;
  return password && confirmPassword && password !== confirmPassword
    ? { passwordMismatch: true }
    : null;
}
