import { Routes } from '@angular/router';

export const LANDING_ROUTES: Routes = [
  {
    path: '',
    pathMatch: 'full',
    title: 'Clinicq — Appointment booking and waitlist for one clinic',
    loadComponent: () => import('./landing').then((m) => m.Landing),
  },
];
