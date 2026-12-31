import { Routes } from '@angular/router';
import { patientGuard } from '../../core/auth/auth.guards';
import { patientPage } from '../../shared/page-route';

export const PATIENTS_ROUTES: Routes = [
  { ...patientPage('account', 'Account and data', 'account'), canActivate: [patientGuard] },
];
