import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { catchError, throwError } from 'rxjs';
import { AuthSession } from './auth-session';

/** Adds the CSRF header to same-origin mutations and redirects expired API sessions to login. */
export const authInterceptor: HttpInterceptorFn = (request, next) => {
  const session = inject(AuthSession);
  const router = inject(Router);
  const isSameOriginRoute = request.url.startsWith('/bff/') || request.url.startsWith('/v1/');
  const isMutation = !['GET', 'HEAD', 'OPTIONS'].includes(request.method);
  const csrfToken = session.csrfToken();
  const outgoing =
    isMutation && isSameOriginRoute && csrfToken && !request.headers.has('X-CSRF-Token')
      ? request.clone({ setHeaders: { 'X-CSRF-Token': csrfToken } })
      : request;

  return next(outgoing).pipe(
    catchError((error: unknown) => {
      const isProtectedApi =
        error instanceof HttpErrorResponse &&
        error.status === 401 &&
        request.url.startsWith('/v1/') &&
        !request.url.startsWith('/v1/auth/');
      if (isProtectedApi) {
        session.clear();
        const returnUrl = router.url;
        if (!returnUrl.startsWith('/login')) {
          void router.navigate(['/login'], {
            queryParams: returnUrl && returnUrl !== '/' ? { returnUrl } : {},
          });
        }
      }
      return throwError(() => error);
    }),
  );
};
