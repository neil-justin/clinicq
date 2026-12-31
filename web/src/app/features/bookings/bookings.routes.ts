import { Routes } from '@angular/router';
import { patientGuard } from '../../core/auth/auth.guards';
import { patientPage } from '../../shared/page-route';

export const BOOKINGS_ROUTES: Routes = [
  patientPage('book/confirmation', 'Booking confirmed', 'confirmation'),
  patientPage('book', 'Confirm your booking', 'book'),
  { ...patientPage('appointments', 'Your appointments', 'appointments'), canActivate: [patientGuard] },
];
