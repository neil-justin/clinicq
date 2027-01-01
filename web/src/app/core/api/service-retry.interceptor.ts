import { HttpEvent, HttpInterceptorFn } from '@angular/common/http';
import { Observable, catchError, switchMap, throwError, timer } from 'rxjs';
import { isServiceUnavailable } from './service-errors';

const RETRY_WINDOW_MS = 150_000;
const RETRY_DELAY_MS = 4_000;

/** Retries safe reads while the free-hosted API wakes; never replays writes. */
export const serviceRetryInterceptor: HttpInterceptorFn = (request, next) => {
  if (request.method !== 'GET' || !request.url.startsWith('/v1/')) return next(request);
  const startedAt = Date.now();

  const attempt = (): Observable<HttpEvent<unknown>> =>
    next(request).pipe(
      catchError((error: unknown) => {
        if (
          !isServiceUnavailable(error) ||
          Date.now() - startedAt + RETRY_DELAY_MS >= RETRY_WINDOW_MS
        ) {
          return throwError(() => error);
        }
        return timer(RETRY_DELAY_MS).pipe(switchMap(() => attempt()));
      }),
    );

  return attempt();
};
