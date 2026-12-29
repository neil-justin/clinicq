import { provideHttpClient } from '@angular/common/http';
import { ApplicationConfig, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideRouter, withComponentInputBinding, withInMemoryScrolling } from '@angular/router';
import { API_BASE_URL } from './core/api/clinic-api';
import { RUNTIME_CONFIG, readRuntimeConfig } from './core/config/runtime-config';
import { routes } from './app.routes';

const runtimeConfig = readRuntimeConfig();

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideHttpClient(),
    { provide: RUNTIME_CONFIG, useValue: runtimeConfig },
    { provide: API_BASE_URL, useValue: runtimeConfig.apiBaseUrl },
    provideRouter(
      routes,
      withComponentInputBinding(),
      withInMemoryScrolling({ scrollPositionRestoration: 'top' }),
    ),
  ],
};
