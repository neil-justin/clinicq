import { Routes } from '@angular/router';
import { page } from '../../shared/page-route';

export const AUTH_ROUTES: Routes = [
  {
    path: 'login',
    title: 'Sign in — Clinicq',
    loadComponent: () => import('./login').then((m) => m.Login),
  },
  page('signup', '/signup', 'auth'),
  page('verify-email', '/verify-email', 'auth'),
  page('forgot-password', '/forgot-password', 'auth'),
  page('reset-password', '/reset-password', 'auth'),
];
