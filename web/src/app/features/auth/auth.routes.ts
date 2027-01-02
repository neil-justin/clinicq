import { Routes } from '@angular/router';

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
  {
    path: 'forgot-password',
    title: 'Forgot password — Clinicq',
    loadComponent: () => import('./forgot-password').then((m) => m.ForgotPassword),
  },
  {
    path: 'reset-password',
    title: 'Reset password — Clinicq',
    loadComponent: () => import('./reset-password').then((m) => m.ResetPassword),
  },
  {
    path: 'accept-invite',
    title: 'Set up your account — Clinicq',
    loadComponent: () => import('./accept-invite').then((m) => m.AcceptInvite),
  },
];
