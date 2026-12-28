import { Routes } from '@angular/router';
import { page } from '../../shared/page-route';

export const STAFF_ROUTES: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'schedule' },
  page('schedule', '/staff/schedule', 'staff'),
  page('slots', '/staff/slots', 'staff'),
  page('bookings', '/staff/bookings', 'staff'),
  page('waitlist', '/staff/waitlist', 'staff'),
  page('payments', '/staff/payments', 'staff'),
  page('operations', '/staff/operations', 'staff'),
];
