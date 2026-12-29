import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { authInterceptor } from '../../core/auth/auth.interceptor';
import { VerifyEmail } from './verify-email';

const routes = [
  { path: 'verify-email', component: VerifyEmail },
  { path: 'login', component: VerifyEmail },
];

describe('VerifyEmail page', () => {
  let http: HttpTestingController;
  let router: Router;

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [VerifyEmail],
      providers: [
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
        provideRouter(routes),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    router = TestBed.inject(Router);
  });

  afterEach(() => http.verify());

  it('verifies a deep-link token and confirms success', async () => {
    await router.navigateByUrl('/verify-email?token=verify-token');
    const fixture = TestBed.createComponent(VerifyEmail);
    fixture.detectChanges();

    const request = http.expectOne('/v1/auth/verify-email');
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual({ token: 'verify-token' });
    request.flush(null, { status: 204, statusText: 'No Content' });
    fixture.detectChanges();

    const element = fixture.nativeElement as HTMLElement;
    expect(element.textContent).toContain('Your email is verified.');
    expect(element.querySelector('a[href="/login"]')).not.toBeNull();
  });

  it('shows an expired link state and lets the visitor resend', async () => {
    await router.navigateByUrl('/verify-email?token=stale-token');
    const fixture = TestBed.createComponent(VerifyEmail);
    fixture.detectChanges();
    http.expectOne('/v1/auth/verify-email').flush(
      {
        type: 'about:blank',
        title: 'invalid_verification_token',
        status: 400,
        code: 'invalid_verification_token',
      },
      { status: 400, statusText: 'Bad Request' },
    );
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.textContent).toContain('invalid or has expired');

    const input = element.querySelector<HTMLInputElement>('#verify-email-address')!;
    input.value = 'ana@example.test';
    input.dispatchEvent(new Event('input'));
    element.querySelector('form')?.dispatchEvent(new Event('submit'));
    const resend = http.expectOne('/v1/auth/resend-verification');
    resend.flush({ status: 'verification_sent' }, { status: 202, statusText: 'Accepted' });
    fixture.detectChanges();

    expect(element.textContent).toContain('If that account still needs verification');
  });

  it('reports the resend rate limit with Retry-After', async () => {
    await router.navigateByUrl('/verify-email');
    const fixture = TestBed.createComponent(VerifyEmail);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    const input = element.querySelector<HTMLInputElement>('#verify-email-address')!;
    input.value = 'ana@example.test';
    input.dispatchEvent(new Event('input'));
    element.querySelector('form')?.dispatchEvent(new Event('submit'));
    http.expectOne('/v1/auth/resend-verification').flush(
      {
        type: 'about:blank',
        title: 'verification_rate_limited',
        status: 429,
        code: 'verification_rate_limited',
      },
      { status: 429, statusText: 'Too Many Requests', headers: { 'Retry-After': '120' } },
    );
    fixture.detectChanges();

    expect(element.querySelector('[role="alert"]')?.textContent).toContain(
      'Try again in 120 seconds.',
    );
  });
});
