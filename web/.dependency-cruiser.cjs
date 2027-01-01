const slices = [
  'assistant',
  'auth',
  'bookings',
  'catalog',
  'errors',
  'landing',
  'legal',
  'patients',
  'payments',
  'staff',
  'waitlist',
];

module.exports = {
  forbidden: [
    {
      name: 'no-circular',
      severity: 'error',
      from: {},
      to: { circular: true },
    },
    ...slices.map((slice) => ({
      name: `no-cross-slice-into-${slice}`,
      severity: 'error',
      from: { path: '^src/app/features/', pathNot: `^src/app/features/${slice}/` },
      to: { path: `^src/app/features/${slice}/` },
    })),
    {
      name: 'features-do-not-import-app-root',
      severity: 'error',
      from: { path: '^src/app/features/' },
      to: { path: '^src/app/[^/]+$' },
    },
    {
      name: 'shared-and-core-do-not-import-features',
      severity: 'error',
      from: { path: '^src/app/(shared|core)/' },
      to: { path: '^src/app/features/' },
    },
    {
      name: 'no-unlisted-feature-slice',
      severity: 'error',
      from: { path: '^src/app/' },
      to: { path: `^src/app/features/(?!(?:${slices.join('|')})/)` },
    },
    {
      name: 'no-nested-feature-folders',
      severity: 'error',
      from: { path: '^src/app/' },
      to: { path: '^src/app/features/[^/]+/.+/' },
    },
  ],
  options: {
    doNotFollow: { path: 'node_modules' },
    tsConfig: { fileName: 'tsconfig.app.json' },
    tsPreCompilationDeps: true,
    enhancedResolveOptions: { extensions: ['.ts', '.js'] },
  },
};
