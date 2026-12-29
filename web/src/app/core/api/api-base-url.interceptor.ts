import { HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { API_BASE_URL } from './api-base-url';

/** Prefixes generated relative /v1 calls with the runtime API base URL. */
export const apiBaseUrlInterceptor: HttpInterceptorFn = (request, next) => {
  const baseUrl = inject(API_BASE_URL).replace(/\/$/, '');
  if (!baseUrl || !request.url.startsWith('/v1')) return next(request);
  return next(request.clone({ url: `${baseUrl}${request.url}` }));
};
