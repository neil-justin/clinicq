import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { authInterceptor } from '../../core/auth/auth.interceptor';
import { AcceptInvite } from './accept-invite';

const routes = [
  { path: 'accept-invite', component: AcceptInvite },
  { path: 'login', component: AcceptInvite },
];

describe('AcceptInvite page', () => {
  let http: HttpTestingController;
  let router: Router;

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [AcceptInvite],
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
    await router.navigateByUrl(token ? `/accept-invite?token=${token}` : '/accept-invite');
    const fixture = TestBed.createComponent(AcceptInvite);
    fixture.detectChanges();
    return { fixture, element: fixture.nativeElement as HTMLElement };
  }

  function fill(element: HTMLElement, name: string, password: string, confirm: string) {
    const inputs = element.querySelectorAll<HTMLInputElement>('input');
    inputs[0].value = name;
    inputs[0].dispatchEvent(new Event('input'));
    inputs[1].value = password;
    inputs[1].dispatchEvent(new Event('input'));
    inputs[2].value = confirm;
    inputs[2].dispatchEvent(new Event('input'));
  }

  it('shows an invalid-link state when the token is missing', async () => {
    const { element } = await render(null);

    expect(element.querySelector('[role="alert"]')?.textContent).toContain('missing or invalid');
    http.expectNone('/v1/auth/accept-invite');
  });

  it('validates name, password rule and confirmation before submitting', async () => {
    const { fixture, element } = await render('invite-token');
    fill(element, '', 'short', 'different');
    element.querySelector('form')?.dispatchEvent(new Event('submit'));
    fixture.detectChanges();

    expect(element.textContent).toContain('Enter your name');
    expect(element.textContent).toContain('Passwords do not match.');
    http.expectNone('/v1/auth/accept-invite');
  });

  it('creates the account and redirects to login with a success notice', async () => {
    const { fixture, element } = await render('invite-token');
    fill(element, 'New Staff', 'a brand new correct horse phrase', 'a brand new correct horse phrase');
    element.querySelector('form')?.dispatchEvent(new Event('submit'));
    const request = http.expectOne('/v1/auth/accept-invite');
    expect(request.request.body).toEqual({
      token: 'invite-token',
      name: 'New Staff',
      password: 'a brand new correct horse phrase',
    });
    request.flush({ status: 'account_created' }, { status: 201, statusText: 'Created' });
    await fixture.whenStable();

    expect(router.url).toBe('/login?notice=invite-accepted');
  });

  it('turns an expired token response into the invalid-link state', async () => {
    const { fixture, element } = await render('expired-token');
    fill(element, 'New Staff', 'a brand new correct horse phrase', 'a brand new correct horse phrase');
    element.querySelector('form')?.dispatchEvent(new Event('submit'));
    http.expectOne('/v1/auth/accept-invite').flush(
      {
        type: 'about:blank',
        title: 'invalid_invitation_token',
        status: 400,
        code: 'invalid_invitation_token',
      },
      { status: 400, statusText: 'Bad Request' },
    );
    fixture.detectChanges();

    expect(element.querySelector('[role="alert"]')?.textContent).toContain('invalid or has expired');
  });
});
