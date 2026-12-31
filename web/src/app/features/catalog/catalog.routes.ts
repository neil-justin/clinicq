import { Routes } from '@angular/router';
import { patientGuard } from '../../core/auth/auth.guards';

export const CATALOG_ROUTES: Routes = [
  {
    path: '',
    title: 'Find care — Clinicq',
    canActivate: [patientGuard],
    loadComponent: () => import('./discovery').then((m) => m.Discovery),
  },
];
