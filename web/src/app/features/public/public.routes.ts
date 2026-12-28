import { Routes } from '@angular/router';
import { page } from '../../shared/page-route';

export const PUBLIC_ROUTES: Routes = [
  page('', '/', 'public'),
  page('login', '/login', 'public'),
  page('signup', '/signup', 'public'),
  page('verify-email', '/verify-email', 'public'),
  page('forgot-password', '/forgot-password', 'public'),
  page('reset-password', '/reset-password', 'public'),
];
