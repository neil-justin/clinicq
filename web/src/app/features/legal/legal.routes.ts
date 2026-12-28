import { Routes } from '@angular/router';
import { page } from '../../shared/page-route';

export const LEGAL_ROUTES: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'privacy' },
  page(
    'privacy',
    'Privacy policy',
    'How the clinic handles appointment and account information.',
    'Legal',
  ),
  page('terms', 'Terms of service', 'Rules for using the clinic booking service.', 'Legal'),
];
