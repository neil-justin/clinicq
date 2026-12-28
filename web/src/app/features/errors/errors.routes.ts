import { Routes } from '@angular/router';
import { page } from '../../shared/page-route';

export const ERROR_ROUTES: Routes = [
  page('error', '/error', 'errors'),
  page('forbidden', '/forbidden', 'errors'),
  page('not-found', '/not-found', 'errors'),
  page('**', '**', 'errors'),
];
