import { Routes } from '@angular/router';
import { patientGuard } from '../../core/auth/auth.guards';

export const PATIENTS_ROUTES: Routes = [
  {
    path: 'account',
    title: 'Account — Clinicq',
    canActivate: [patientGuard],
    loadComponent: () => import('./account').then((m) => m.Account),
  },
];
