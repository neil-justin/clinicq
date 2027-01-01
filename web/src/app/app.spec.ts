import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Title } from '@angular/platform-browser';
import { provideNativeDateAdapter } from '@angular/material/core';
import { Router, provideRouter, withComponentInputBinding } from '@angular/router';
import { App } from './app';
import { routes } from './app.routes';
import { authInterceptor } from './core/auth/auth.interceptor';

describe('App shell', () => {
  let fixture: ComponentFixture<App>;
  let router: Router;
  let title: Title;
  let http: HttpTestingController;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [App],
      providers: [
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
        provideRouter(routes, withComponentInputBinding()),
        provideNativeDateAdapter(),
      ],
    }).compileComponents();

    fixture = TestBed.createComponent(App);
    router = TestBed.inject(Router);
    title = TestBed.inject(Title);
    http = TestBed.inject(HttpTestingController);
    fixture.detectChanges();
    http
      .expectOne('/bff/session')
      .flush(
        { type: 'about:blank', title: 'unauthenticated', status: 401, code: 'unauthenticated' },
        { status: 401, statusText: 'Unauthorized' },
      );
    await fixture.whenStable();
  });

  afterEach(() => {
    http.verify();
  });

  it('renders the landmarks, skip link and brand mark without signed-out nav', async () => {
    await router.navigateByUrl('/login');
    fixture.detectChanges();
    await fixture.whenStable();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.querySelector('a[href="#main-content"]')?.textContent?.trim()).toBe(
      'Skip to main content',
    );
    expect(element.querySelector('header a')?.getAttribute('aria-label')).toBe('Clinicq home');
    expect(element.querySelector('header a .brand-name')).toBeNull();
    expect(element.querySelector('main#main-content')).not.toBeNull();
    expect(element.querySelector('header nav')).toBeNull();
  });

  it('renders public and auth routes in the route map', async () => {
    const cases: ReadonlyArray<readonly [string, string, string]> = [
      ['/legal/privacy', '/legal/privacy', 'legal'],
      ['/legal/terms', '/legal/terms', 'legal'],
      ['/error', '/error', 'errors'],
      ['/forbidden', '/forbidden', 'errors'],
      ['/not-found', '/not-found', 'errors'],
      ['/this-page-does-not-exist', '**', 'errors'],
    ];

    for (const [url, path, section] of cases) {
      await router.navigateByUrl(url);
      fixture.detectChanges();
      await fixture.whenStable();

      const element = fixture.nativeElement as HTMLElement;
      expect(element.querySelector('h1')?.textContent?.trim()).toBe(path);
      expect(element.querySelector('article p')?.textContent?.trim()).toBe(section);
      expect(title.getTitle()).toBe(`${path} — Clinicq`);
    }
  });

  it('renders the sign-in page and redirects unauthenticated protected routes with returnUrl', async () => {
    await router.navigateByUrl('/login');
    fixture.detectChanges();
    await fixture.whenStable();
    expect((fixture.nativeElement as HTMLElement).querySelector('h1')?.textContent?.trim()).toBe(
      'Sign in to Clinicq',
    );
    expect(title.getTitle()).toBe('Sign in — Clinicq');

    for (const protectedPath of ['/find-care', '/book', '/book/confirmation', '/appointments', '/waitlist', '/account', '/chat', '/checkout/return']) {
      await router.navigateByUrl(protectedPath);
      fixture.detectChanges();
      await fixture.whenStable();
      expect(router.url).toBe(`/login?returnUrl=${encodeURIComponent(protectedPath)}`);
    }

    await router.navigateByUrl('/staff/bookings');
    fixture.detectChanges();
    await fixture.whenStable();
    expect(router.url).toBe('/login?returnUrl=%2Fstaff%2Fbookings');
  });

  it('renders signup and email verification pages', async () => {
    await router.navigateByUrl('/signup');
    fixture.detectChanges();
    await fixture.whenStable();
    expect((fixture.nativeElement as HTMLElement).querySelector('h1')?.textContent?.trim()).toBe(
      'Create your Clinicq account',
    );
    expect(title.getTitle()).toBe('Create account — Clinicq');

    await router.navigateByUrl('/verify-email');
    fixture.detectChanges();
    await fixture.whenStable();
    expect((fixture.nativeElement as HTMLElement).querySelector('h1')?.textContent?.trim()).toBe(
      'Check your inbox',
    );
    expect(title.getTitle()).toBe('Verify email — Clinicq');

    await router.navigateByUrl('/forgot-password');
    fixture.detectChanges();
    await fixture.whenStable();
    expect((fixture.nativeElement as HTMLElement).querySelector('h1')?.textContent?.trim()).toBe(
      'Forgot your password?',
    );
    expect(title.getTitle()).toBe('Forgot password — Clinicq');

    await router.navigateByUrl('/reset-password?token=test-token');
    fixture.detectChanges();
    await fixture.whenStable();
    expect((fixture.nativeElement as HTMLElement).querySelector('h1')?.textContent?.trim()).toBe(
      'Choose a new password',
    );
    expect(title.getTitle()).toBe('Reset password — Clinicq');
  });

  it('renders the public landing page at the root without the app shell header', async () => {
    await router.navigateByUrl('/');
    fixture.detectChanges();
    await fixture.whenStable();

    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('h1')?.textContent?.replace(/\s+/g, ' ').trim()).toBe(
      'Clinic booking, from first click to paid deposit.',
    );
    expect(element.querySelectorAll('header')).toHaveLength(1);
    expect(element.querySelector('.site-header')).toBeNull();
    expect(element.querySelector('main#main-content')).not.toBeNull();
    expect(title.getTitle()).toBe(
      'Clinicq — Online doctor appointment booking by Neil Justin Mallari',
    );
  });

  it('redirects the legal root to its first page', async () => {
    await router.navigateByUrl('/legal');
    fixture.detectChanges();
    await fixture.whenStable();
    expect(router.url).toBe('/legal/privacy');
  });
});
