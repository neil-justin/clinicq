import { Routes } from '@angular/router';
import { patientGuard } from '../../core/auth/auth.guards';
import { patientPage } from '../../shared/page-route';

export const WAITLIST_ROUTES: Routes = [
  { ...patientPage('waitlist', 'Waitlist requests', 'waitlist'), canActivate: [patientGuard] },
];
