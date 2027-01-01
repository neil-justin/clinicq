import { HttpEvent, HttpInterceptorFn } from '@angular/common/http';
import { Observable, catchError, switchMap, throwError, timer } from 'rxjs';
import { isServiceUnavailable } from './service-errors';

const READ_RETRY_WINDOW_MS = 150_000;
const SIGN_IN_RETRY_WINDOW_MS = 240_000;
const RETRY_DELAY_MS = 4_000;
const SIGN_IN_PATHS = new Set(['/bff/auth/login', '/bff/auth/google']);

function errorCode(error: unknown): unknown {
  const candidate = error as { code?: unknown; error?: { code?: unknown } } | null;
  return candidate?.code ?? candidate?.error?.code;
}

/** Retries safe reads, and sign-in only when BFF confirms credentials were not sent. */
export const serviceRetryInterceptor: HttpInterceptorFn = (request, next) => {
  const path = request.url.split('?', 1)[0];
  const isRead = request.method === 'GET' && request.url.startsWith('/v1/');
  const isSignIn = request.method === 'POST' && SIGN_IN_PATHS.has(path);
  if (!isRead && !isSignIn) return next(request);

  const windowMs = isSignIn ? SIGN_IN_RETRY_WINDOW_MS : READ_RETRY_WINDOW_MS;
  const retryable = isSignIn
    ? (error: unknown) => errorCode(error) === 'service_not_ready'
    : isServiceUnavailable;
  const startedAt = Date.now();

  const attempt = (): Observable<HttpEvent<unknown>> =>
    next(request).pipe(
      catchError((error: unknown) => {
        if (
          !retryable(error) ||
          Date.now() - startedAt + RETRY_DELAY_MS >= windowMs
        ) {
          return throwError(() => error);
        }
        return timer(RETRY_DELAY_MS).pipe(switchMap(() => attempt()));
      }),
    );

  return attempt();
};
