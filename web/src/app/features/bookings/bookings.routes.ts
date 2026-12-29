import { Routes } from '@angular/router';
import { patientGuard } from '../../core/auth/auth.guards';
import { page } from '../../shared/page-route';

export const BOOKINGS_ROUTES: Routes = [
  page('book/confirmation', '/book/confirmation', 'bookings'),
  page('book', '/book', 'bookings'),
  { ...page('appointments', '/appointments', 'bookings'), canActivate: [patientGuard] },
];
