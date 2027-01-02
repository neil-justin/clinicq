import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { authInterceptor } from '../../core/auth/auth.interceptor';
import { Login } from './login';

const testRoutes = [
  { path: '', component: Login },
  { path: 'login', component: Login },
  { path: 'find-care', component: Login },
  { path: 'staff/schedule', component: Login },
  { path: 'signup', component: Login },
  { path: 'forgot-password', component: Login },
  { path: 'verify-email', component: Login },
];

describe('Login page', () => {
  let http: HttpTestingController;
  let router: Router;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [Login],
      providers: [
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
        provideRouter(testRoutes),
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    router = TestBed.inject(Router);
  });

  afterEach(() => http.verify());

  function fill(email: string, password: string) {
    const fixture = TestBed.createComponent(Login);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    const inputs = element.querySelectorAll<HTMLInputElement>('input');
    inputs[0].value = email;
    inputs[0].dispatchEvent(new Event('input'));
    inputs[1].value = password;
    inputs[1].dispatchEvent(new Event('input'));
    fixture.detectChanges();
    return { fixture, element };
  }

  it('renders the current year in the footer', () => {
    const fixture = TestBed.createComponent(Login);
    fixture.detectChanges();
    const footer = fixture.nativeElement.querySelector('.auth-footer') as HTMLElement;
    expect(footer.textContent).toContain(`© ${new Date().getFullYear()} Clinicq`);
  });

  it('validates empty fields before calling the BFF', () => {
    const { fixture, element } = fill('not-an-email', '');
    element.querySelector('form')?.dispatchEvent(new Event('submit'));
    fixture.detectChanges();

    expect(element.querySelectorAll('.field-error').length).toBeGreaterThan(0);
    http.expectNone('/bff/auth/login');
  });

  it('shows a rate-limit message with Retry-After and stays on the form', () => {
    const { fixture, element } = fill('ana@example.test', 'correct horse battery staple');
    element.querySelector('form')?.dispatchEvent(new Event('submit'));
    const request = http.expectOne('/bff/auth/login');
    expect(request.request.body).toEqual({
      email: 'ana@example.test',
      password: 'correct horse battery staple',
    });
    request.flush(
      {
        type: 'about:blank',
        title: 'login_rate_limited',
        status: 429,
        detail: 'Too many login attempts. Retry later.',
        code: 'login_rate_limited',
      },
      { status: 429, statusText: 'Too Many Requests', headers: { 'Retry-After': '30' } },
    );
    fixture.detectChanges();

    expect(
      (fixture.nativeElement as HTMLElement).querySelector('[role="alert"]')?.textContent,
    ).toContain('Try again in 30 seconds.');
  });

  it('navigates to the role landing page after a patient signs in', async () => {
    const { fixture, element } = fill('ana@example.test', 'correct horse battery staple');
    element.querySelector('form')?.dispatchEvent(new Event('submit'));
    http.expectOne('/bff/auth/login').flush({
      authenticated: true,
      role: 'patient',
      expiresAtUtc: '2026-12-30T12:15:00Z',
      refreshTokenExpiresAtUtc: '2027-01-29T12:00:00Z',
      csrfToken: 'csrf-token',
    });
    await fixture.whenStable();

    expect(router.url).toBe('/find-care');
  });

  it('exchanges a Google credential through the BFF and lands by role', async () => {
    const fixture = TestBed.createComponent(Login);
    fixture.detectChanges();
    fixture.componentInstance.googleSignIn('google-id-token');
    const request = http.expectOne('/bff/auth/google');
    expect(request.request.body).toEqual({ idToken: 'google-id-token' });
    request.flush({
      authenticated: true,
      role: 'staff',
      expiresAtUtc: '2026-12-30T12:15:00Z',
      refreshTokenExpiresAtUtc: '2027-01-29T12:00:00Z',
      csrfToken: 'csrf-token',
    });
    await fixture.whenStable();

    expect(router.url).toBe('/staff/schedule');
  });

  it('does not show an upstream HTML error body in the form error', () => {
    const { fixture, element } = fill('ana@example.test', 'correct horse battery staple');
    element.querySelector('form')?.dispatchEvent(new Event('submit'));
    http
      .expectOne('/bff/auth/login')
      .flush('<!DOCTYPE html><html><body>502 Bad Gateway</body></html>', {
        status: 502,
        statusText: 'Bad Gateway',
      });
    fixture.detectChanges();

    const alert = (fixture.nativeElement as HTMLElement).querySelector('[role="alert"]');
    expect(alert?.textContent).toContain('Sign in failed. Try again.');
    expect(alert?.textContent).not.toContain('<');
    expect(alert?.textContent).not.toContain('Bad Gateway');
  });

  it('shows the Google failure message when the backend rejects the token', () => {
    const fixture = TestBed.createComponent(Login);
    fixture.detectChanges();
    fixture.componentInstance.googleSignIn('bad-google-token');
    http.expectOne('/bff/auth/google').flush(
      {
        type: 'about:blank',
        title: 'invalid_google_token',
        status: 401,
        code: 'invalid_google_token',
      },
      { status: 401, statusText: 'Unauthorized' },
    );
    fixture.detectChanges();

    expect(
      (fixture.nativeElement as HTMLElement).querySelector('[role="alert"]')?.textContent,
    ).toContain('Google sign-in could not be verified.');
  });

  it('shows the invite accepted notice on login', async () => {
    await router.navigateByUrl('/login?notice=invite-accepted');
    const fixture = TestBed.createComponent(Login);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('[role="status"]')?.textContent).toContain('Your account is ready');
  });

  it('sends a staff user to the staff console when no returnUrl is present', async () => {
    const { fixture, element } = fill('staff@example.test', 'correct horse battery staple');
    element.querySelector('form')?.dispatchEvent(new Event('submit'));
    http.expectOne('/bff/auth/login').flush({
      authenticated: true,
      role: 'staff',
      expiresAtUtc: '2026-12-30T12:15:00Z',
      refreshTokenExpiresAtUtc: '2027-01-29T12:00:00Z',
      csrfToken: 'csrf-token',
    });
    await fixture.whenStable();

    expect(router.url).toBe('/staff/schedule');
  });

  it('sends an admin user to the staff console when no returnUrl is present', async () => {
    const { fixture, element } = fill('admin@example.test', 'correct horse battery staple');
    element.querySelector('form')?.dispatchEvent(new Event('submit'));
    http.expectOne('/bff/auth/login').flush({
      authenticated: true,
      role: 'admin',
      expiresAtUtc: '2026-12-30T12:15:00Z',
      refreshTokenExpiresAtUtc: '2027-01-29T12:00:00Z',
      csrfToken: 'csrf-token',
    });
    await fixture.whenStable();

    expect(router.url).toBe('/staff/schedule');
  });
});
