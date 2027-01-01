import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { ApplicationConfig, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideRouter, withComponentInputBinding, withInMemoryScrolling } from '@angular/router';
import { provideNativeDateAdapter } from '@angular/material/core';
import { API_BASE_URL } from './core/api/api-base-url';
import { apiBaseUrlInterceptor } from './core/api/api-base-url.interceptor';
import { serviceRetryInterceptor } from './core/api/service-retry.interceptor';
import { serviceWakeInterceptor } from './core/api/service-wake-status';
import { authInterceptor } from './core/auth/auth.interceptor';
import { RUNTIME_CONFIG, readRuntimeConfig } from './core/config/runtime-config';
import { routes } from './app.routes';

const runtimeConfig = readRuntimeConfig();

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideHttpClient(
      withInterceptors([
        serviceWakeInterceptor,
        serviceRetryInterceptor,
        authInterceptor,
        apiBaseUrlInterceptor,
      ]),
    ),
    provideNativeDateAdapter(),
    { provide: RUNTIME_CONFIG, useValue: runtimeConfig },
    { provide: API_BASE_URL, useValue: runtimeConfig.apiBaseUrl },
    provideRouter(
      routes,
      withComponentInputBinding(),
      withInMemoryScrolling({
        anchorScrolling: 'enabled',
        scrollPositionRestoration: 'top',
      }),
    ),
  ],
};
