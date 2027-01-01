import { mkdirSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const webRoot = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const target = process.argv[2]
  ? resolve(webRoot, process.argv[2])
  : join(webRoot, 'dist', 'web', 'browser', 'config.js');
const config = {
  apiBaseUrl: (process.env.WEB_API_BASE_URL ?? '').replace(/\/$/, ''),
  googleClientId: process.env.WEB_GOOGLE_CLIENT_ID ?? '',
  sentryDsn: process.env.WEB_SENTRY_DSN ?? '',
  environment: process.env.WEB_ENVIRONMENT ?? process.env.NODE_ENV ?? 'production',
  paymentsSandbox: (process.env.WEB_PAYMENTS_SANDBOX ?? 'true').toLowerCase() !== 'false',
};

mkdirSync(dirname(target), { recursive: true });
writeFileSync(target, `window.__CLINICQ_CONFIG__ = ${JSON.stringify(config, null, 2)};\n`);
console.log(`Wrote ${target}`);
