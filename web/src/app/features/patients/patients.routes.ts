import { Routes } from '@angular/router';
import { patientGuard } from '../../core/auth/auth.guards';
import { page } from '../../shared/page-route';

export const PATIENTS_ROUTES: Routes = [
  { ...page('account', '/account', 'patients'), canActivate: [patientGuard] },
];
