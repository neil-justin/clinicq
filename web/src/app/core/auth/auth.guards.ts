import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { AuthSession } from './auth-session';

async function signedIn(session: AuthSession): Promise<void> {
  await session.ensureLoaded();
}

export const authGuard: CanActivateFn = async (_route, state) => {
  const session = inject(AuthSession);
  const router = inject(Router);
  await signedIn(session);
  if (session.authenticated()) return true;
  return router.createUrlTree(['/login'], {
    queryParams: state.url && state.url !== '/' ? { returnUrl: state.url } : {},
  });
};

export const patientGuard: CanActivateFn = async (_route, state) => {
  const session = inject(AuthSession);
  const router = inject(Router);
  await signedIn(session);
  if (!session.authenticated())
    return router.createUrlTree(['/login'], {
      queryParams: state.url && state.url !== '/' ? { returnUrl: state.url } : {},
    });
  return session.isPatient() ? true : router.createUrlTree(['/forbidden']);
};

export const staffGuard: CanActivateFn = async (_route, state) => {
  const session = inject(AuthSession);
  const router = inject(Router);
  await signedIn(session);
  if (!session.authenticated())
    return router.createUrlTree(['/login'], {
      queryParams: state.url && state.url !== '/' ? { returnUrl: state.url } : {},
    });
  return session.isStaff() ? true : router.createUrlTree(['/forbidden']);
};

export const adminGuard: CanActivateFn = async (_route, state) => {
  const session = inject(AuthSession);
  const router = inject(Router);
  await signedIn(session);
  if (!session.authenticated())
    return router.createUrlTree(['/login'], {
      queryParams: state.url && state.url !== '/' ? { returnUrl: state.url } : {},
    });
  return session.isAdmin() ? true : router.createUrlTree(['/forbidden']);
};
