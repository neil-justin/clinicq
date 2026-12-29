import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const webRoot = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const repoRoot = resolve(webRoot, '..');
const openapiPath = join(repoRoot, 'docs', 'openapi', 'v1.json');
const generatedDir = join(webRoot, 'src', 'app', 'core', 'api', 'generated');

const document = JSON.parse(readFileSync(openapiPath, 'utf8'));
const schemas = document.components?.schemas ?? {};

function refName(ref) {
  return ref.slice(ref.lastIndexOf('/') + 1);
}

function propertyKey(name) {
  return /^[A-Za-z_$][\w$]*$/.test(name) ? name : JSON.stringify(name);
}

function wrapUnion(type) {
  return type.includes(' | ') || type.includes(' & ') ? `(${type})` : type;
}

function objectType(schema, indent = '') {
  const properties = Object.entries(schema.properties ?? {});
  if (properties.length === 0) {
    if (schema.additionalProperties && typeof schema.additionalProperties === 'object') {
      return `Record<string, ${schemaToTs(schema.additionalProperties, indent)}>`;
    }
    return 'Record<string, unknown>';
  }
  const required = new Set(schema.required ?? []);
  const nextIndent = `${indent}  `;
  const lines = properties.map(([name, property]) => {
    const optional = required.has(name) ? '' : '?';
    return `${nextIndent}${propertyKey(name)}${optional}: ${schemaToTs(property, nextIndent)};`;
  });
  return `{\n${lines.join('\n')}\n${indent}}`;
}

function schemaToTs(schema, indent = '') {
  if (!schema || typeof schema !== 'object') return 'unknown';
  if (schema.$ref) return refName(schema.$ref);
  if (schema.enum) return schema.enum.map((value) => JSON.stringify(value)).join(' | ');
  if (schema.oneOf) return schema.oneOf.map((item) => schemaToTs(item, indent)).join(' | ');
  if (schema.anyOf) return schema.anyOf.map((item) => schemaToTs(item, indent)).join(' | ');
  if (schema.allOf)
    return schema.allOf.map((item) => wrapUnion(schemaToTs(item, indent))).join(' & ');

  const rawTypes = Array.isArray(schema.type) ? schema.type : schema.type ? [schema.type] : [];
  const nullable = schema.nullable === true || rawTypes.includes('null');
  const types = rawTypes.filter((type) => type !== 'null');

  let result;
  if (types.length === 0) {
    result = schema.properties
      ? objectType(schema, indent)
      : schema.items
        ? `Array<${schemaToTs(schema.items, indent)}>`
        : 'unknown';
  } else {
    const parts = [];
    for (const type of types) {
      if (type === 'string') parts.push('string');
      else if (type === 'integer' || type === 'number') parts.push('number');
      else if (type === 'boolean') parts.push('boolean');
      else if (type === 'null') continue;
      else if (type === 'array') parts.push(`Array<${schemaToTs(schema.items, indent)}>`);
      else if (type === 'object')
        parts.push(schema.properties ? objectType(schema, indent) : 'Record<string, unknown>');
      else parts.push('unknown');
    }
    result = [...new Set(parts)].join(' | ') || 'unknown';
  }

  return nullable ? `${wrapUnion(result)} | null` : result;
}

function generateModels() {
  const names = Object.keys(schemas).sort();
  const blocks = names.map((name) => {
    const schema = schemas[name];
    if (schema.type === 'object' && schema.properties) {
      return `export interface ${name} ${objectType(schema)}`;
    }
    return `export type ${name} = ${schemaToTs(schema)};`;
  });
  return [
    '/* Generated from docs/openapi/v1.json by web/scripts/generate-api-client.mjs. Do not edit. */',
    '',
    ...blocks.flatMap((block) => [block, '']),
  ].join('\n');
}

function capitalize(value) {
  return value.charAt(0).toUpperCase() + value.slice(1);
}

function operationName(method, path) {
  const segments = path.split('/').filter(Boolean).slice(1);
  const parts = segments.map((segment) => {
    if (segment.startsWith('{') && segment.endsWith('}'))
      return `By${capitalize(segment.slice(1, -1))}`;
    return segment
      .split('-')
      .map((part) => capitalize(part))
      .join('');
  });
  return `${method.toLowerCase()}${parts.join('')}`;
}

function generateOperations() {
  const entries = [];
  for (const path of Object.keys(document.paths).sort()) {
    const pathItem = document.paths[path];
    for (const method of ['get', 'post', 'put', 'patch', 'delete']) {
      const operation = pathItem[method];
      if (!operation) continue;
      entries.push({
        name: operationName(method, path),
        method: method.toUpperCase(),
        path,
        secured: Boolean(operation.security?.some((requirement) => 'Bearer' in requirement)),
      });
    }
  }
  const duplicate = entries.find(
    (entry, index) => entries.findIndex((other) => other.name === entry.name) !== index,
  );
  if (duplicate) throw new Error(`Duplicate generated operation name: ${duplicate.name}`);

  const lines = entries.map(
    (entry) =>
      `  ${entry.name}: { method: '${entry.method}', path: '${entry.path}', secured: ${entry.secured} },`,
  );
  return [
    '/* Generated from docs/openapi/v1.json by web/scripts/generate-api-client.mjs. Do not edit. */',
    '',
    'export const API_OPERATIONS = {',
    ...lines,
    '} as const;',
    '',
    'export type ApiOperationName = keyof typeof API_OPERATIONS;',
    '',
  ].join('\n');
}

const outputs = new Map([
  [join(generatedDir, 'models.ts'), generateModels()],
  [join(generatedDir, 'operations.ts'), generateOperations()],
]);

const check = process.argv.includes('--check');
let changed = false;
for (const [file, content] of outputs) {
  let current = null;
  try {
    current = readFileSync(file, 'utf8');
  } catch {
    current = null;
  }
  if (current === content) continue;
  changed = true;
  if (check) {
    console.error(`Generated API client is stale: ${file}`);
  } else {
    mkdirSync(dirname(file), { recursive: true });
    writeFileSync(file, content);
    console.log(`Wrote ${file}`);
  }
}
if (check && changed) process.exit(1);
if (check) console.log('Generated API client is up to date.');
