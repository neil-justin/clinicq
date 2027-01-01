import { expect, test } from '@playwright/test';

const googleSession = {
  authenticated: true,
  role: 'patient',
  expiresAtUtc: '2099-01-01T00:00:00Z',
  refreshTokenExpiresAtUtc: '2099-01-31T00:00:00Z',
  csrfToken: 'e2e-csrf',
};

async function mockGoogleIdentity(page: import('@playwright/test').Page) {
  await page.route('**/config.js', (route) =>
    route.fulfill({
      contentType: 'application/javascript',
      body: `window.__CLINICQ_CONFIG__ = ${JSON.stringify({
        apiBaseUrl: '',
        googleClientId: 'e2e-web-client',
        sentryDsn: '',
        environment: 'e2e',
      })};`,
    }),
  );
  await page.route('**/bff/session', (route) =>
    route.fulfill({
      status: 401,
      contentType: 'application/json',
      body: JSON.stringify({ code: 'unauthenticated' }),
    }),
  );
  await page.route('**/accounts.google.com/gsi/client*', (route) =>
    route.fulfill({
      contentType: 'application/javascript',
      body: `window.google = { accounts: { id: {
        initialize: function (config) { window.__clinicqGoogleCallback = config.callback; },
        renderButton: function (parent) {
          var button = document.createElement('button');
          button.type = 'button';
          button.textContent = 'Continue with Google';
          button.addEventListener('click', function () {
            window.__clinicqGoogleCallback({ credential: 'fake-google-id-token' });
          });
          parent.appendChild(button);
        }
      } } };`,
    }),
  );
}

test('login Continue with Google posts the ID token to the BFF and lands the patient', async ({
  page,
}) => {
  await mockGoogleIdentity(page);
  const googleRequests: unknown[] = [];
  await page.route('**/v1/patients/me', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({ id: 'p1', name: 'Ana Cruz', email: 'ana@example.com' }),
    }),
  );
  await page.route('**/v1/doctors', (route) =>
    route.fulfill({ status: 200, contentType: 'application/json', body: '[]' }),
  );
  await page.route('**/v1/bookings**', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({ items: [], page: 1, pageSize: 100, total: 0 }),
    }),
  );
  await page.route('**/v1/slots**', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      headers: { 'X-Slot-Version': '1', ETag: '"1"' },
      body: JSON.stringify({ items: [], page: 1, pageSize: 10, total: 0 }),
    }),
  );
  await page.route('**/bff/auth/google', async (route) => {
    googleRequests.push(route.request().postDataJSON());
    await route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify(googleSession),
    });
  });

  await page.goto('/login');
  await page.getByRole('button', { name: 'Continue with Google' }).click();

  await expect(page).toHaveURL(/\/find-care$/);
  expect(googleRequests).toEqual([{ idToken: 'fake-google-id-token' }]);
  await page.getByRole('button', { name: 'Account menu' }).click();
  await expect(page.getByRole('menuitem', { name: 'Sign out' })).toBeVisible();
});

test('Continue with Google shows a clear failure state when the token is rejected', async ({
  page,
}) => {
  await mockGoogleIdentity(page);
  await page.route('**/bff/auth/google', (route) =>
    route.fulfill({
      status: 401,
      contentType: 'application/json',
      body: JSON.stringify({
        type: 'about:blank',
        title: 'invalid_google_token',
        status: 401,
        code: 'invalid_google_token',
      }),
    }),
  );

  await page.goto('/signup');
  await page.getByRole('button', { name: 'Continue with Google' }).click();

  await expect(page.getByRole('alert')).toContainText('Google sign-in could not be verified.');
  await expect(page).toHaveURL(/\/signup$/);
});
