import { readdirSync, readFileSync, statSync } from 'node:fs';
import { dirname, join, posix, relative, resolve, sep } from 'node:path';
import { fileURLToPath } from 'node:url';

const webRoot = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const appRoot = join(webRoot, 'src', 'app');

const rootFiles = new Set(['app.ts', 'app.html', 'app.config.ts', 'app.routes.ts', 'app.spec.ts']);
const allowedTopLevel = new Set(['core', 'features', 'shared']);
const allowedSlices = new Set([
  'assistant',
  'auth',
  'bookings',
  'catalog',
  'errors',
  'legal',
  'patients',
  'payments',
  'staff',
  'waitlist',
]);
const routeTableDeclaration = /(?:routes|Routes)\s*:\s*Routes\s*=/;
const importSpecifier = /(?:from\s+|import\s*\(\s*)['"]([^'"]+)['"]/g;

function walk(dir) {
  return readdirSync(dir).flatMap((entry) => {
    const abs = join(dir, entry);
    if (statSync(abs).isDirectory()) return walk(abs);
    return [abs];
  });
}

const files = walk(appRoot).map((abs) => {
  const rel = relative(appRoot, abs).split(sep).join('/');
  return { abs, rel };
});
const violations = [];

for (const { rel } of files) {
  const parts = rel.split('/');
  if (parts.length === 1) {
    if (!rootFiles.has(rel)) violations.push(`${rel}: unexpected root file`);
    continue;
  }
  if (!allowedTopLevel.has(parts[0])) {
    violations.push(`${rel}: top-level folder must be one of ${[...allowedTopLevel].join(', ')}`);
  }
  if (parts[0] === 'features') {
    const slice = parts[1];
    if (!slice || parts.length < 3) {
      violations.push(`${rel}: feature files must sit inside a named slice folder`);
    } else if (!allowedSlices.has(slice)) {
      violations.push(`${rel}: feature slice ${slice} is not in the allowlist`);
    }
  }
}

for (const slice of allowedSlices) {
  const sliceRoutes = `features/${slice}/${slice}.routes.ts`;
  if (!files.some((file) => file.rel === sliceRoutes)) {
    violations.push(`${sliceRoutes}: missing route file for slice ${slice}`);
  }
}

for (const { abs, rel } of files) {
  if (!rel.endsWith('.ts')) continue;
  const text = readFileSync(abs, 'utf8');

  if (rel.endsWith('.routes.ts')) {
    const valid = rel === 'app.routes.ts' || /^features\/[^/]+\/[^/]+\.routes\.ts$/.test(rel);
    if (!valid) violations.push(`${rel}: route files belong in app.routes.ts or features/<slice>/`);
    const sliceName = rel.includes('/') ? rel.split('/')[2]?.replace('.routes.ts', '') : null;
    if (rel !== 'app.routes.ts' && sliceName !== rel.split('/')[1]) {
      violations.push(`${rel}: route file must be named <slice>.routes.ts`);
    }
  } else if (routeTableDeclaration.test(text) && rel !== 'app.routes.ts') {
    violations.push(`${rel}: route tables belong in app.routes.ts or slice route files`);
  }

  for (const match of text.matchAll(importSpecifier)) {
    const spec = match[1];
    if (!spec.startsWith('.')) continue;
    const target = posix.normalize(posix.join(posix.dirname(rel), spec));
    if (
      !target.startsWith('features/') &&
      !target.startsWith('shared/') &&
      !target.startsWith('core/')
    ) {
      continue;
    }
    if (rel.startsWith('features/')) {
      const slice = rel.split('/')[1];
      if (target.startsWith('features/') && !target.startsWith(`features/${slice}/`)) {
        violations.push(`${rel}: imports another feature slice (${spec})`);
      } else if (
        !target.startsWith(`features/${slice}/`) &&
        !target.startsWith('shared/') &&
        !target.startsWith('core/')
      ) {
        violations.push(`${rel}: feature slice imports app root or unknown folder (${spec})`);
      }
    }
    if ((rel.startsWith('shared/') || rel.startsWith('core/')) && target.startsWith('features/')) {
      violations.push(`${rel}: cross-cutting code imports a feature slice (${spec})`);
    }
  }
}

if (violations.length) {
  console.error('Architecture checks failed:');
  for (const violation of violations) console.error(`- ${violation}`);
  process.exit(1);
}

console.log(`Architecture checks passed (${files.length} files).`);
