import { HttpInterceptorFn } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { Observable, finalize } from 'rxjs';

const WAKE_NOTICE_DELAY_MS = 1_500;

/** Shows a waking notice only when an API request is still waiting after a short delay. */
@Injectable({ providedIn: 'root' })
export class ServiceWakeStatus {
  private readonly slowRequests = signal(0);
  readonly waking = computed(() => this.slowRequests() > 0);

  track<T>(request: Observable<T>): Observable<T> {
    let slow = false;
    const timer = setTimeout(() => {
      slow = true;
      this.slowRequests.update((count) => count + 1);
    }, WAKE_NOTICE_DELAY_MS);
    return request.pipe(
      finalize(() => {
        clearTimeout(timer);
        if (slow) this.slowRequests.update((count) => Math.max(0, count - 1));
      }),
    );
  }
}

export const serviceWakeInterceptor: HttpInterceptorFn = (request, next) => {
  if (!request.url.startsWith('/bff/') && !request.url.startsWith('/v1/')) return next(request);
  return inject(ServiceWakeStatus).track(next(request));
};
