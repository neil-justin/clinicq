import { Routes } from '@angular/router';
import { page } from '../../shared/page-route';

export const AUTH_ROUTES: Routes = [
  {
    path: 'login',
    title: 'Sign in — Clinicq',
    loadComponent: () => import('./login').then((m) => m.Login),
  },
  {
    path: 'signup',
    title: 'Create account — Clinicq',
    loadComponent: () => import('./signup').then((m) => m.Signup),
  },
  {
    path: 'verify-email',
    title: 'Verify email — Clinicq',
    loadComponent: () => import('./verify-email').then((m) => m.VerifyEmail),
  },
  page('forgot-password', '/forgot-password', 'auth'),
  page('reset-password', '/reset-password', 'auth'),
];
