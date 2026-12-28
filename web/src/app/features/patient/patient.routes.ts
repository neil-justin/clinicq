import { Routes } from '@angular/router';
import { page } from '../../shared/page-route';

export const PATIENT_ROUTES: Routes = [
  page(
    'book/confirmation',
    'Booking confirmed',
    'Review the details of your new appointment.',
    'Patient',
  ),
  page(
    'book',
    'Book an appointment',
    'Search open slots and book a deposit-protected appointment.',
    'Patient',
  ),
  page('waitlist', 'Waitlist', 'Join a waitlist and check your place for a doctor.', 'Patient'),
  page(
    'appointments',
    'Appointments',
    'View upcoming bookings, cancel, and check refunds.',
    'Patient',
  ),
  page(
    'account',
    'Account and data',
    'Review your profile, export your data, or delete your account.',
    'Patient',
  ),
  page('chat', 'Chat', 'Ask booking questions in plain language.', 'Patient'),
  page(
    'checkout/return',
    'Payment status',
    'Return from hosted checkout and confirm payment status.',
    'Patient',
  ),
];
