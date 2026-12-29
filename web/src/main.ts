import { bootstrapApplication } from '@angular/platform-browser';
import { appConfig } from './app/app.config';
import { App } from './app/app';
import { readRuntimeConfig } from './app/core/config/runtime-config';

const runtimeConfig = readRuntimeConfig();
if (runtimeConfig.sentryDsn) {
  void import('@sentry/angular')
    .then((Sentry) =>
      Sentry.init({
        dsn: runtimeConfig.sentryDsn,
        environment: runtimeConfig.environment,
        tracesSampleRate: 0.1,
      }),
    )
    .catch((error) => console.error('Sentry failed to load', error));
}

bootstrapApplication(App, appConfig).catch((err) => console.error(err));
