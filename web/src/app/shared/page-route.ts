import { Route } from '@angular/router';

/** Defines a lazy placeholder page; feature lessons replace each call with its real component. */
export function page(path: string, heading: string, description: string, section: string): Route {
  return {
    path,
    title: `${heading} — Clinicq`,
    data: { heading, description, section },
    loadComponent: () => import('./page-placeholder').then((m) => m.PagePlaceholder),
  };
}
