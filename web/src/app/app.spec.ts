import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Title } from '@angular/platform-browser';
import { Router, provideRouter, withComponentInputBinding } from '@angular/router';
import { App } from './app';
import { routes } from './app.routes';

describe('App shell', () => {
  let fixture: ComponentFixture<App>;
  let router: Router;
  let title: Title;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [App],
      providers: [provideRouter(routes, withComponentInputBinding())],
    }).compileComponents();

    fixture = TestBed.createComponent(App);
    router = TestBed.inject(Router);
    title = TestBed.inject(Title);
    fixture.detectChanges();
    await fixture.whenStable();
  });

  it('renders landmarks, skip link, and navigation', () => {
    const element = fixture.nativeElement as HTMLElement;

    expect(element.querySelector('a.skip-link')?.getAttribute('href')).toBe('#main-content');
    expect(element.querySelector('header nav[aria-label="Primary"]')).not.toBeNull();
    expect(element.querySelector('main#main-content')).not.toBeNull();
    expect(element.querySelector('footer nav[aria-label="Legal"]')).not.toBeNull();
    expect(
      Array.from(element.querySelectorAll('header nav a')).map((link) => link.textContent?.trim()),
    ).toContain('Home');
    expect(
      Array.from(element.querySelectorAll('footer nav a')).map((link) => link.textContent?.trim()),
    ).toEqual(['Privacy', 'Terms']);
  });

  it('marks the current page in navigation accessibly', async () => {
    await router.navigateByUrl('/login');
    fixture.detectChanges();
    await fixture.whenStable();

    const currentLinks = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll('header nav a[aria-current="page"]'),
    );

    expect(currentLinks.map((link) => link.textContent?.trim())).toEqual(['Log in']);
  });

  it('renders every route in the route map with its title', async () => {
    const cases: ReadonlyArray<readonly [string, string]> = [
      ['/', 'Home'],
      ['/login', 'Log in'],
      ['/signup', 'Create an account'],
      ['/verify-email', 'Verify your email'],
      ['/forgot-password', 'Forgot password'],
      ['/reset-password', 'Reset password'],
      ['/legal/privacy', 'Privacy policy'],
      ['/legal/terms', 'Terms of service'],
      ['/book', 'Book an appointment'],
      ['/book/confirmation', 'Booking confirmed'],
      ['/waitlist', 'Waitlist'],
      ['/appointments', 'Appointments'],
      ['/account', 'Account and data'],
      ['/chat', 'Chat'],
      ['/checkout/return', 'Payment status'],
      ['/staff/schedule', 'Staff schedule'],
      ['/staff/slots', 'Staff slots'],
      ['/staff/bookings', 'Staff bookings'],
      ['/staff/waitlist', 'Staff waitlist'],
      ['/staff/payments', 'Staff payments'],
      ['/staff/operations', 'Staff operations'],
      ['/error', 'Something went wrong'],
      ['/forbidden', 'Access denied'],
      ['/not-found', 'Page not found'],
      ['/this-page-does-not-exist', 'Page not found'],
    ];

    for (const [url, heading] of cases) {
      await router.navigateByUrl(url);
      fixture.detectChanges();
      await fixture.whenStable();

      const element = fixture.nativeElement as HTMLElement;
      expect(element.querySelector('h1')?.textContent?.trim()).toBe(heading);
      expect(title.getTitle()).toBe(`${heading} — Clinicq`);
    }
  });

  it('redirects the staff and legal roots to their first page', async () => {
    await router.navigateByUrl('/staff');
    fixture.detectChanges();
    await fixture.whenStable();
    expect(router.url).toBe('/staff/schedule');

    await router.navigateByUrl('/legal');
    fixture.detectChanges();
    await fixture.whenStable();
    expect(router.url).toBe('/legal/privacy');
  });
});
