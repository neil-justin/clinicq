import { Routes } from '@angular/router';
import { patientGuard } from '../../core/auth/auth.guards';

export const ASSISTANT_ROUTES: Routes = [
  {
    path: 'chat',
    title: 'Chat — Clinicq',
    canActivate: [patientGuard],
    loadComponent: () => import('./chat').then((m) => m.Chat),
  },
];
