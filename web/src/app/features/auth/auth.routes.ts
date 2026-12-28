import { Routes } from '@angular/router';
import { page } from '../../shared/page-route';

export const AUTH_ROUTES: Routes = [
  page('login', '/login', 'auth'),
  page('signup', '/signup', 'auth'),
  page('verify-email', '/verify-email', 'auth'),
  page('forgot-password', '/forgot-password', 'auth'),
  page('reset-password', '/reset-password', 'auth'),
];
