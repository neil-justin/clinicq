import { Routes } from '@angular/router';
import { page } from '../../shared/page-route';

export const LEGAL_ROUTES: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'privacy' },
  page('privacy', '/legal/privacy', 'legal'),
  page('terms', '/legal/terms', 'legal'),
];
