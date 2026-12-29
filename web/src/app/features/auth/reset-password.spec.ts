import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { authInterceptor } from '../../core/auth/auth.interceptor';
import { ResetPassword } from './reset-password';

const routes = [
  { path: 'reset-password', component: ResetPassword },
  { path: 'forgot-password', component: ResetPassword },
  { path: 'login', component: ResetPassword },
];

describe('ResetPassword page', () => {
  let http: HttpTestingController;
  let router: Router;

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [ResetPassword],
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

  async function render(token: string | null) {
    await router.navigateByUrl(token ? `/reset-password?token=${token}` : '/reset-password');
    const fixture = TestBed.createComponent(ResetPassword);
    fixture.detectChanges();
    return { fixture, element: fixture.nativeElement as HTMLElement };
  }

  function fill(element: HTMLElement, password: string, confirm: string) {
    const inputs = element.querySelectorAll<HTMLInputElement>('input');
    inputs[0].value = password;
    inputs[0].dispatchEvent(new Event('input'));
    inputs[1].value = confirm;
    inputs[1].dispatchEvent(new Event('input'));
  }

  it('shows an invalid-link state when the token is missing', async () => {
    const { element } = await render(null);

    expect(element.querySelector('[role="alert"]')?.textContent).toContain('missing or invalid');
    expect(element.querySelector('a[href="/forgot-password"]')).not.toBeNull();
    http.expectNone('/v1/auth/reset-password');
  });

  it('validates the password rule and confirmation before submitting', async () => {
    const { fixture, element } = await render('reset-token');
    fill(element, 'short', 'different');
    element.querySelector('form')?.dispatchEvent(new Event('submit'));
    fixture.detectChanges();

    expect(element.textContent).toContain('Passwords do not match.');
    http.expectNone('/v1/auth/reset-password');
  });

  it('resets the password and links back to sign in', async () => {
    const { fixture, element } = await render('reset-token');
    fill(element, 'a brand new correct horse phrase', 'a brand new correct horse phrase');
    element.querySelector('form')?.dispatchEvent(new Event('submit'));
    const request = http.expectOne('/v1/auth/reset-password');
    expect(request.request.body).toEqual({
      token: 'reset-token',
      newPassword: 'a brand new correct horse phrase',
    });
    request.flush(null, { status: 204, statusText: 'No Content' });
    fixture.detectChanges();

    expect(element.textContent).toContain('Your password has been updated.');
    expect(element.querySelector('a[href="/login"]')).not.toBeNull();
  });

  it('turns an expired token response into the request-new-link state', async () => {
    const { fixture, element } = await render('expired-token');
    fill(element, 'a brand new correct horse phrase', 'a brand new correct horse phrase');
    element.querySelector('form')?.dispatchEvent(new Event('submit'));
    http.expectOne('/v1/auth/reset-password').flush(
      {
        type: 'about:blank',
        title: 'invalid_reset_token',
        status: 400,
        code: 'invalid_reset_token',
      },
      { status: 400, statusText: 'Bad Request' },
    );
    fixture.detectChanges();

    expect(element.querySelector('[role="alert"]')?.textContent).toContain(
      'invalid or has expired',
    );
    expect(element.querySelector('a[href="/forgot-password"]')).not.toBeNull();
  });
});
