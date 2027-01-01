import { InjectionToken } from '@angular/core';

export interface ClinicqRuntimeConfig {
  apiBaseUrl: string;
  googleClientId: string;
  sentryDsn: string;
  environment: string;
  paymentsSandbox: boolean;
}

export const RUNTIME_CONFIG = new InjectionToken<ClinicqRuntimeConfig>('RUNTIME_CONFIG', {
  providedIn: 'root',
  factory: () => readRuntimeConfig(),
});

const defaults: ClinicqRuntimeConfig = {
  apiBaseUrl: '',
  googleClientId: '',
  sentryDsn: '',
  environment: 'development',
  paymentsSandbox: true,
};

declare global {
  interface Window {
    __CLINICQ_CONFIG__?: Partial<ClinicqRuntimeConfig>;
  }
}

export function readRuntimeConfig(): ClinicqRuntimeConfig {
  const loaded = typeof window === 'undefined' ? undefined : window.__CLINICQ_CONFIG__;
  return {
    ...defaults,
    ...loaded,
    apiBaseUrl: (loaded?.apiBaseUrl ?? defaults.apiBaseUrl).replace(/\/$/, ''),
  };
}
