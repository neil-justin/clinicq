import { Route } from '@angular/router';

/** Defines a lazy placeholder page; feature lessons replace each call with its real component. */
export function page(path: string, fullPath: string, section: string): Route {
  return {
    path,
    title: `${fullPath} — Clinicq`,
    data: { path: fullPath, section },
    loadComponent: () => import('./page-placeholder').then((m) => m.PagePlaceholder),
  };
}
