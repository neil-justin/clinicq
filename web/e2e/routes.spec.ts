import { expect, test } from '@playwright/test';

const publicRoutes: ReadonlyArray<readonly [string, string, string?]> = [
  ['/', 'Find care and book a visit'],
  ['/login', 'Sign in to Clinicq', 'Sign in'],
  ['/signup', 'Create your Clinicq account', 'Create account'],
  ['/verify-email?token=e2e-token', 'Check your inbox', 'Verify email'],
  ['/forgot-password', 'Forgot your password?', 'Forgot password'],
  ['/reset-password?token=e2e-token', 'Choose a new password', 'Reset password'],
  ['/legal/privacy', '/legal/privacy'],
  ['/legal/terms', '/legal/terms'],
  ['/book', 'Confirm your booking'],
  ['/book/confirmation', 'Booking confirmed'],
  ['/error', '/error'],
  ['/forbidden', '/forbidden'],
  ['/not-found', '/not-found'],
  ['/deep-link-that-does-not-exist', '**'],
];

for (const [url, heading, title] of publicRoutes) {
  test(`deep link ${url} resolves to ${heading}`, async ({ page }) => {
    const response = await page.goto(url);
    expect(response?.status()).toBe(200);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(heading);
    await expect(page).toHaveTitle(`${title ?? heading} — Clinicq`);
  });
}

const guardedRoutes: ReadonlyArray<readonly [string, string]> = [
  ['/appointments', '/appointments'],
  ['/waitlist', '/waitlist'],
  ['/account', '/account'],
  ['/chat', '/chat'],
  [
    '/checkout/return?bookingId=11111111-1111-1111-1111-111111111111&paymentId=22222222-2222-2222-2222-222222222222',
    '/checkout/return?bookingId=11111111-1111-1111-1111-111111111111&paymentId=22222222-2222-2222-2222-222222222222',
  ],
  ['/staff/schedule', '/staff/schedule'],
  ['/staff/slots', '/staff/slots'],
  ['/staff/bookings', '/staff/bookings'],
  ['/staff/waitlist', '/staff/waitlist'],
  ['/staff/payments', '/staff/payments'],
  ['/staff/operations', '/staff/operations'],
];

for (const [url, returnUrl] of guardedRoutes) {
  test(`deep link ${url} requires sign-in`, async ({ page }) => {
    const response = await page.goto(url);
    expect(response?.status()).toBe(200);
    await expect(page).toHaveURL(
      new RegExp(
        `/login\\?returnUrl=${encodeURIComponent(returnUrl).replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}$`,
      ),
    );
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Sign in to Clinicq');
  });
}

test('authenticated staff reach staff deep links and patients are sent to forbidden', async ({
  page,
}) => {
  await page.route('**/bff/session', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        authenticated: true,
        role: 'staff',
        expiresAtUtc: '2099-01-01T00:00:00Z',
        refreshTokenExpiresAtUtc: '2099-01-31T00:00:00Z',
        csrfToken: 'e2e-csrf',
      }),
    }),
  );

  await page.goto('/staff/bookings');
  await expect(page).toHaveURL(/\/staff\/bookings$/);
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('/staff/bookings');
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible();

  await page.goto('/account');
  await expect(page).toHaveURL(/\/forbidden$/);
});

test('authenticated patients reach patient deep links and are sent to forbidden on staff routes', async ({
  page,
}) => {
  await page.route('**/bff/session', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        authenticated: true,
        role: 'patient',
        expiresAtUtc: '2099-01-01T00:00:00Z',
        refreshTokenExpiresAtUtc: '2099-01-31T00:00:00Z',
        csrfToken: 'e2e-csrf',
      }),
    }),
  );

  await page.goto('/appointments');
  await expect(page).toHaveURL(/\/appointments$/);
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('/appointments');

  await page.goto('/staff/schedule');
  await expect(page).toHaveURL(/\/forbidden$/);
});

test('root paths redirect to their first route', async ({ page }) => {
  await page.goto('/legal');
  await expect(page).toHaveURL(/\/legal\/privacy$/);
});
