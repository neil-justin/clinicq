import { HttpInterceptorFn } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { Observable, finalize } from 'rxjs';

const WAKE_NOTICE_DELAY_MS = 1_500;
const WAKE_NOTICE_EXIT_MS = 160;

/** Shows a waking notice only when an API request is still waiting after a short delay. */
@Injectable({ providedIn: 'root' })
export class ServiceWakeStatus {
  private readonly slowRequests = signal(0);
  private readonly closing = signal(false);
  private closeTimer: ReturnType<typeof setTimeout> | null = null;
  readonly waking = computed(() => this.slowRequests() > 0);
  readonly leaving = computed(() => this.closing() && this.slowRequests() === 0);
  readonly visible = computed(() => this.waking() || this.closing());

  track<T>(request: Observable<T>): Observable<T> {
    let slow = false;
    const timer = setTimeout(() => {
      slow = true;
      if (this.closeTimer !== null) {
        clearTimeout(this.closeTimer);
        this.closeTimer = null;
      }
      this.closing.set(false);
      this.slowRequests.update((count) => count + 1);
    }, WAKE_NOTICE_DELAY_MS);
    return request.pipe(
      finalize(() => {
        clearTimeout(timer);
        if (!slow) return;
        const remaining = Math.max(0, this.slowRequests() - 1);
        this.slowRequests.set(remaining);
        if (remaining > 0) return;
        // Keep the element in the DOM while the slide-up animation runs.
        this.closing.set(true);
        this.closeTimer = setTimeout(() => {
          this.closeTimer = null;
          this.closing.set(false);
        }, WAKE_NOTICE_EXIT_MS);
      }),
    );
  }
}

export const serviceWakeInterceptor: HttpInterceptorFn = (request, next) => {
  if (!request.url.startsWith('/bff/') && !request.url.startsWith('/v1/')) return next(request);
  return inject(ServiceWakeStatus).track(next(request));
};
