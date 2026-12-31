import { Route } from '@angular/router';

/** Defines a lazy placeholder page. */
export function page(path: string, fullPath: string, section: string): Route {
  return {
    path,
    title: `${fullPath} — Clinicq`,
    data: { path: fullPath, section },
    loadComponent: () => import('./page-placeholder').then((m) => m.PagePlaceholder),
  };
}

/** Defines a lazy patient-flow page rendered from the Clinic letter mockups. */
export function patientPage(
  path: string,
  title: string,
  variant: 'find-care' | 'book' | 'confirmation' | 'appointments' | 'waitlist' | 'account' | 'chat' | 'checkout' | 'payment-status',
): Route {
  return {
    path,
    title: `${title} — Clinicq`,
    data: { variant },
    loadComponent: () => import('./patient-page').then((m) => m.PatientPage),
  };
}
