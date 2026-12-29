# Clinicq web client

Angular 22 web app for patients and clinic staff. See the repository root `README.md`
for local setup.

```bash
npm ci
npm start                      # http://localhost:4200
npm run build
npm run generate:api           # regenerate models/operations from docs/openapi/v1.json
npm run check:api              # fail if generated API files are stale
npm run test:architecture
npm test -- --watch=false      # architecture, API drift check, then unit tests
```
