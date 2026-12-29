import { Routes } from '@angular/router';
import { patientGuard } from '../../core/auth/auth.guards';
import { page } from '../../shared/page-route';

export const ASSISTANT_ROUTES: Routes = [
  { ...page('chat', '/chat', 'assistant'), canActivate: [patientGuard] },
];
