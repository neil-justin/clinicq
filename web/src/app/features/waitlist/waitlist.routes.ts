import { Routes } from '@angular/router';
import { patientGuard } from '../../core/auth/auth.guards';

export const WAITLIST_ROUTES: Routes = [
  {
    path: 'waitlist',
    title: 'Waitlist — Clinicq',
    canActivate: [patientGuard],
    loadComponent: () => import('./waitlist').then((m) => m.Waitlist),
  },
];
