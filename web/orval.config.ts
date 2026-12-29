import { defineConfig } from 'orval';

export default defineConfig({
  clinicq: {
    input: { target: '../docs/openapi/v1.json' },
    output: {
      mode: 'single',
      target: './src/app/core/api/generated/clinic-api.ts',
      schemas: './src/app/core/api/generated/models',
      client: 'angular',
      clean: true,
      prettier: true,
    },
  },
});
