import { Routes } from '@angular/router';
import { page } from '../../shared/page-route';

export const STAFF_ROUTES: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'schedule' },
  page('schedule', 'Staff schedule', 'Plan the clinic schedule and manage availability.', 'Staff'),
  page('slots', 'Staff slots', 'Review free and booked slots, and remove unbooked slots.', 'Staff'),
  page(
    'bookings',
    'Staff bookings',
    'Find patient bookings and manage schedule exceptions.',
    'Staff',
  ),
  page('waitlist', 'Staff waitlist', 'Review waitlist entries and offers.', 'Staff'),
  page('payments', 'Staff payments', 'Review deposits, refunds, and payment status.', 'Staff'),
  page(
    'operations',
    'Staff operations',
    'Replay dead letters and monitor background jobs.',
    'Staff',
  ),
];
