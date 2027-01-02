import { Routes } from '@angular/router';
import { adminGuard } from '../../core/auth/auth.guards';
import { page } from '../../shared/page-route';

export const STAFF_ROUTES: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'schedule' },
  {
    path: 'schedule',
    title: 'Schedule — Clinicq',
    loadComponent: () => import('./schedule').then((m) => m.Schedule),
  },
  {
    path: 'slots',
    title: 'Slots — Clinicq',
    loadComponent: () => import('./slots').then((m) => m.Slots),
  },
  {
    path: 'bookings',
    title: 'Bookings — Clinicq',
    loadComponent: () => import('./bookings').then((m) => m.Bookings),
  },
  {
    path: 'waitlist',
    title: 'Waitlist — Clinicq',
    loadComponent: () => import('./waitlist').then((m) => m.Waitlist),
  },
  {
    path: 'payments',
    title: 'Payments — Clinicq',
    loadComponent: () => import('./payments').then((m) => m.Payments),
  },
  {
    path: 'operations',
    title: 'Operations — Clinicq',
    loadComponent: () => import('./operations').then((m) => m.Operations),
  },
  {
    path: 'team',
    title: 'Team — Clinicq',
    canActivate: [adminGuard],
    loadComponent: () => import('./team').then((m) => m.Team),
  },
];
