import { Routes } from '@angular/router';
import { page } from '../../shared/page-route';

export const PATIENT_ROUTES: Routes = [
  page('book/confirmation', '/book/confirmation', 'patient'),
  page('book', '/book', 'patient'),
  page('waitlist', '/waitlist', 'patient'),
  page('appointments', '/appointments', 'patient'),
  page('account', '/account', 'patient'),
  page('chat', '/chat', 'patient'),
  page('checkout/return', '/checkout/return', 'patient'),
];
