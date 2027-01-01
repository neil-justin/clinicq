import { Routes } from '@angular/router';

export const LANDING_ROUTES: Routes = [
  {
    path: '',
    pathMatch: 'full',
    title: 'Clinicq — Online doctor appointment booking by Neil Justin Mallari',
    loadComponent: () => import('./landing').then((m) => m.Landing),
  },
];
