import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { authInterceptor } from '../../core/auth/auth.interceptor';
import { ForgotPassword } from './forgot-password';

const routes = [
  { path: 'forgot-password', component: ForgotPassword },
  { path: 'login', component: ForgotPassword },
];

describe('ForgotPassword page', () => {
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [ForgotPassword],
      providers: [
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
        provideRouter(routes),
      ],
    });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('requests a reset link and shows the non-enumerating confirmation', () => {
    const fixture = TestBed.createComponent(ForgotPassword);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    const input = element.querySelector<HTMLInputElement>('#forgot-email')!;
    input.value = 'ana@example.test';
    input.dispatchEvent(new Event('input'));
    element.querySelector('form')?.dispatchEvent(new Event('submit'));
    const request = http.expectOne('/v1/auth/forgot-password');
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual({ email: 'ana@example.test' });
    request.flush({ status: 'reset_requested' }, { status: 202, statusText: 'Accepted' });
    fixture.detectChanges();

    expect(element.textContent).toContain('If an account exists for that email');
  });

  it('shows the rate-limit Retry-After message', () => {
    const fixture = TestBed.createComponent(ForgotPassword);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    const input = element.querySelector<HTMLInputElement>('#forgot-email')!;
    input.value = 'ana@example.test';
    input.dispatchEvent(new Event('input'));
    element.querySelector('form')?.dispatchEvent(new Event('submit'));
    http.expectOne('/v1/auth/forgot-password').flush(
      {
        type: 'about:blank',
        title: 'password_reset_rate_limited',
        status: 429,
        code: 'password_reset_rate_limited',
      },
      { status: 429, statusText: 'Too Many Requests', headers: { 'Retry-After': '60' } },
    );
    fixture.detectChanges();

    expect(element.querySelector('[role="alert"]')?.textContent).toContain(
      'Try again in 60 seconds.',
    );
  });
});
