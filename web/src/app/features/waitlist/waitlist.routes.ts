import { Routes } from '@angular/router';
import { patientGuard } from '../../core/auth/auth.guards';
import { page } from '../../shared/page-route';

export const WAITLIST_ROUTES: Routes = [
  { ...page('waitlist', '/waitlist', 'waitlist'), canActivate: [patientGuard] },
];
