import { InjectionToken } from '@angular/core';

/** Base URL for API calls. Empty string keeps requests same-origin. */
export const API_BASE_URL = new InjectionToken<string>('API_BASE_URL', {
  providedIn: 'root',
  factory: () => '',
});
