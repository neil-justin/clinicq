import { Routes } from '@angular/router';
import { page } from './shared/page-route';

export const routes: Routes = [
  {
    path: '',
    loadChildren: () => import('./features/public/public.routes').then((m) => m.PUBLIC_ROUTES),
  },
  {
    path: 'legal',
    loadChildren: () => import('./features/legal/legal.routes').then((m) => m.LEGAL_ROUTES),
  },
  {
    path: '',
    loadChildren: () => import('./features/patient/patient.routes').then((m) => m.PATIENT_ROUTES),
  },
  {
    path: 'staff',
    loadChildren: () => import('./features/staff/staff.routes').then((m) => m.STAFF_ROUTES),
  },
  page(
    'error',
    'Something went wrong',
    'An unexpected error stopped this page from loading.',
    'Error',
  ),
  page('forbidden', 'Access denied', 'You do not have permission to open this page.', 'Error'),
  page('not-found', 'Page not found', 'The page you asked for does not exist.', 'Error'),
  page('**', 'Page not found', 'The page you asked for does not exist.', 'Error'),
];
