import { Routes } from '@angular/router';
import { staffGuard } from './core/auth/auth.guards';
import { LANDING_ROUTES } from './features/landing/landing.routes';

export const routes: Routes = [
  ...LANDING_ROUTES,
  {
    path: '',
    loadChildren: () => import('./features/catalog/catalog.routes').then((m) => m.CATALOG_ROUTES),
  },
  {
    path: '',
    loadChildren: () => import('./features/auth/auth.routes').then((m) => m.AUTH_ROUTES),
  },
  {
    path: '',
    loadChildren: () =>
      import('./features/bookings/bookings.routes').then((m) => m.BOOKINGS_ROUTES),
  },
  {
    path: '',
    loadChildren: () =>
      import('./features/waitlist/waitlist.routes').then((m) => m.WAITLIST_ROUTES),
  },
  {
    path: '',
    loadChildren: () =>
      import('./features/patients/patients.routes').then((m) => m.PATIENTS_ROUTES),
  },
  {
    path: '',
    loadChildren: () =>
      import('./features/assistant/assistant.routes').then((m) => m.ASSISTANT_ROUTES),
  },
  {
    path: '',
    loadChildren: () =>
      import('./features/payments/payments.routes').then((m) => m.PAYMENTS_ROUTES),
  },
  {
    path: 'legal',
    loadChildren: () => import('./features/legal/legal.routes').then((m) => m.LEGAL_ROUTES),
  },
  {
    path: 'staff',
    canActivate: [staffGuard],
    loadChildren: () => import('./features/staff/staff.routes').then((m) => m.STAFF_ROUTES),
  },
  {
    path: '',
    loadChildren: () => import('./features/errors/errors.routes').then((m) => m.ERROR_ROUTES),
  },
];
