import { expect, test } from '@playwright/test';

const routes: ReadonlyArray<readonly [string, string]> = [
  ['/', '/'],
  ['/login', '/login'],
  ['/signup', '/signup'],
  ['/verify-email?token=e2e-token', '/verify-email'],
  ['/forgot-password', '/forgot-password'],
  ['/reset-password?token=e2e-token', '/reset-password'],
  ['/legal/privacy', '/legal/privacy'],
  ['/legal/terms', '/legal/terms'],
  ['/book', '/book'],
  ['/book/confirmation', '/book/confirmation'],
  ['/appointments', '/appointments'],
  ['/waitlist', '/waitlist'],
  ['/account', '/account'],
  ['/chat', '/chat'],
  [
    '/checkout/return?bookingId=11111111-1111-1111-1111-111111111111&paymentId=22222222-2222-2222-2222-222222222222',
    '/checkout/return',
  ],
  ['/staff/schedule', '/staff/schedule'],
  ['/staff/slots', '/staff/slots'],
  ['/staff/bookings', '/staff/bookings'],
  ['/staff/waitlist', '/staff/waitlist'],
  ['/staff/payments', '/staff/payments'],
  ['/staff/operations', '/staff/operations'],
  ['/error', '/error'],
  ['/forbidden', '/forbidden'],
  ['/not-found', '/not-found'],
  ['/deep-link-that-does-not-exist', '**'],
];

for (const [url, heading] of routes) {
  test(`deep link ${url} resolves to ${heading}`, async ({ page }) => {
    const response = await page.goto(url);
    expect(response?.status()).toBe(200);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(heading);
    await expect(page).toHaveTitle(`${heading} — Clinicq`);
  });
}

test('root paths redirect to their first route', async ({ page }) => {
  await page.goto('/legal');
  await expect(page).toHaveURL(/\/legal\/privacy$/);
  await page.goto('/staff');
  await expect(page).toHaveURL(/\/staff\/schedule$/);
});
