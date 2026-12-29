import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const webRoot = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const publicDir = join(webRoot, 'public');
const outputDir = join(webRoot, 'dist', 'web', 'browser');
mkdirSync(outputDir, { recursive: true });

let headers = readFileSync(join(publicDir, '_headers'), 'utf8');
const apiOrigin = (process.env.WEB_API_ORIGIN ?? '').replace(/\/$/, '');
if (apiOrigin) {
  if (!/^https?:\/\/[^/\s]+$/.test(apiOrigin))
    throw new Error('WEB_API_ORIGIN must be an http(s) origin');
  headers = headers.replace("connect-src 'self' ", `connect-src 'self' ${apiOrigin} `);
}
const sentryDsn = process.env.WEB_SENTRY_DSN ?? '';
if (sentryDsn) {
  let sentryOrigin;
  try {
    sentryOrigin = new URL(sentryDsn).origin;
  } catch {
    throw new Error('WEB_SENTRY_DSN must be a valid URL');
  }
  if (!/^https?:\/\/[^/\s]+$/.test(sentryOrigin))
    throw new Error('WEB_SENTRY_DSN must be an http(s) URL');
  headers = headers.replace("connect-src 'self' ", `connect-src 'self' ${sentryOrigin} `);
}
const connectSrc = headers.match(/connect-src[^;]*/)?.[0] ?? '';
if (apiOrigin && !connectSrc.includes(apiOrigin))
  throw new Error('CSP connect-src is missing WEB_API_ORIGIN');
if (sentryDsn && !connectSrc.includes(new URL(sentryDsn).origin))
  throw new Error('CSP connect-src is missing the Sentry DSN origin');
writeFileSync(join(outputDir, '_headers'), headers);
console.log(`Wrote static hosting files to ${outputDir}`);
