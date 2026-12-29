import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { catchError, throwError } from 'rxjs';
import { AuthSession } from './auth-session';

/** Adds the CSRF header to same-origin mutations and handles expired or retried API sessions. */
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

  let retriedRefresh = false;
  return next(outgoing).pipe(
    catchError((error: unknown) => {
      if (!(error instanceof HttpErrorResponse)) return throwError(() => error);

      const code =
        typeof error.error === 'object' && error.error !== null && 'code' in error.error
          ? String((error.error as { code?: unknown }).code)
          : null;
      const refreshUnavailable = error.status === 502 && code === 'session_refresh_unavailable';
      if (refreshUnavailable && !retriedRefresh && isSameOriginRoute) {
        retriedRefresh = true;
        return next(outgoing);
      }

      const isProtectedApi =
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
