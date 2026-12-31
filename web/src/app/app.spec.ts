import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Title } from '@angular/platform-browser';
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

  it('renders the landmarks, skip link and brand mark without signed-out nav', () => {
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

  it('renders the clinic letter patient routes', async () => {
    const cases: ReadonlyArray<readonly [string, string, string]> = [
      ['/', 'Find care and book a visit', 'Find care — Clinicq'],
      ['/book', 'Confirm your booking', 'Confirm your booking — Clinicq'],
      ['/book/confirmation', 'Booking confirmed', 'Booking confirmed — Clinicq'],
    ];
    const demo = {
      findCare: { dateLabel: '', doctors: [], services: [], slots: [] },
      book: null,
      confirmation: null,
      appointments: [],
      waitlist: { requests: [], doctors: [] },
      account: null,
      chat: { messages: [], suggestions: [] },
      checkout: null,
      paymentStatus: null,
    };
    for (const [url, heading, expectedTitle] of cases) {
      await router.navigateByUrl(url);
      fixture.detectChanges();
      http.expectOne((request) => request.url.startsWith('/bff/patient-demo')).flush(demo);
      fixture.detectChanges();
      await fixture.whenStable();
      expect((fixture.nativeElement as HTMLElement).querySelector('h1')?.textContent?.trim()).toBe(heading);
      expect(title.getTitle()).toBe(expectedTitle);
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

    await router.navigateByUrl('/appointments');
    fixture.detectChanges();
    await fixture.whenStable();
    expect(router.url).toBe('/login?returnUrl=%2Fappointments');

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

  it('redirects the legal root to its first page', async () => {
    await router.navigateByUrl('/legal');
    fixture.detectChanges();
    await fixture.whenStable();
    expect(router.url).toBe('/legal/privacy');
  });
});
