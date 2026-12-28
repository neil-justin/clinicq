import { Routes } from '@angular/router';
import { page } from '../../shared/page-route';

export const PUBLIC_ROUTES: Routes = [
  page(
    '',
    'Home',
    'Find a doctor, see open appointments, and book a visit at the clinic.',
    'Public',
  ),
  page('login', 'Log in', 'Sign in to manage your appointments and waitlist.', 'Account'),
  page(
    'signup',
    'Create an account',
    'Create a patient account to book and manage appointments.',
    'Account',
  ),
  page(
    'verify-email',
    'Verify your email',
    'Confirm your email address to finish creating your account.',
    'Account',
  ),
  page('forgot-password', 'Forgot password', 'Ask for a password reset link by email.', 'Account'),
  page(
    'reset-password',
    'Reset password',
    'Choose a new password from your reset link.',
    'Account',
  ),
];
