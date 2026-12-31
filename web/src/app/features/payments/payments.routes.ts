import { Routes } from '@angular/router';
import { patientGuard } from '../../core/auth/auth.guards';
import { patientPage } from '../../shared/page-route';

export const PAYMENTS_ROUTES: Routes = [
  { ...patientPage('checkout', 'Pay your deposit', 'checkout'), canActivate: [patientGuard] },
  { ...patientPage('checkout/return', 'Payment status', 'payment-status'), canActivate: [patientGuard] },
];
