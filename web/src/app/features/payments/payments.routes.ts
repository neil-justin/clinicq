import { Routes } from '@angular/router';
import { patientGuard } from '../../core/auth/auth.guards';
import { page } from '../../shared/page-route';

export const PAYMENTS_ROUTES: Routes = [
  {
    ...page('checkout/return', '/checkout/return', 'payments'),
    canActivate: [patientGuard],
  },
];
