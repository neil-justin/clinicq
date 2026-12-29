import { copyFileSync, existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const webRoot = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const publicDir = join(webRoot, 'public');
const outputDir = join(webRoot, 'dist', 'web', 'browser');
mkdirSync(outputDir, { recursive: true });

copyFileSync(join(publicDir, '_redirects'), join(outputDir, '_redirects'));
let headers = readFileSync(join(publicDir, '_headers'), 'utf8');
const apiOrigin = (process.env.WEB_API_ORIGIN ?? '').replace(/\/$/, '');
if (apiOrigin) headers = headers.replace('https://*.onrender.com', apiOrigin);
writeFileSync(join(outputDir, '_headers'), headers);
if (!existsSync(join(outputDir, '_redirects'))) throw new Error('_redirects was not written');
console.log(`Wrote Pages files to ${outputDir}`);
