import { Routes } from '@angular/router';
import { patientGuard } from '../../core/auth/auth.guards';
import { patientPage } from '../../shared/page-route';

export const ASSISTANT_ROUTES: Routes = [
  { ...patientPage('chat', 'Ask Clinicq', 'chat'), canActivate: [patientGuard] },
];
