import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { authInterceptor } from '../../core/auth/auth.interceptor';
import { Signup } from './signup';

const routes = [
  { path: '', component: Signup },
  { path: 'login', component: Signup },
  { path: 'verify-email', component: Signup },
];

describe('Signup page', () => {
  let http: HttpTestingController;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [Signup],
      providers: [
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
        provideRouter(routes),
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  function render(values: { name: string; email: string; password: string; confirm: string }) {
    const fixture = TestBed.createComponent(Signup);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    const fields = ['name', 'email', 'password', 'confirm'];
    const inputs = element.querySelectorAll<HTMLInputElement>('input');
    fields.forEach((field, index) => {
      inputs[index].value = values[field as keyof typeof values];
      inputs[index].dispatchEvent(new Event('input'));
    });
    fixture.detectChanges();
    return { fixture, element };
  }

  it('rejects a short password and mismatched confirmation without calling the API', () => {
    const { fixture, element } = render({
      name: 'Ana Cruz',
      email: 'ana@example.test',
      password: 'short',
      confirm: 'different',
    });
    element.querySelector('form')?.dispatchEvent(new Event('submit'));
    fixture.detectChanges();

    expect(element.querySelectorAll('.field-error').length).toBeGreaterThan(0);
    expect(element.textContent).toContain('Passwords do not match.');
    http.expectNone('/v1/auth/signup');
  });

  it('submits signup to the generated endpoint and shows the verification-sent state', () => {
    const { fixture, element } = render({
      name: 'Ana Cruz',
      email: 'ana@example.test',
      password: 'correct horse battery staple',
      confirm: 'correct horse battery staple',
    });
    element.querySelector('form')?.dispatchEvent(new Event('submit'));
    const request = http.expectOne('/v1/auth/signup');
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual({
      name: 'Ana Cruz',
      email: 'ana@example.test',
      password: 'correct horse battery staple',
    });
    request.flush({ status: 'verification_sent' }, { status: 202, statusText: 'Accepted' });
    fixture.detectChanges();

    expect(element.textContent).toContain('We sent a verification link to your email address.');
    expect(element.querySelector('a[href="/login"]')).not.toBeNull();
  });

  it('shows the duplicate email error from ProblemDetails', () => {
    const { fixture, element } = render({
      name: 'Ana Cruz',
      email: 'taken@example.test',
      password: 'correct horse battery staple',
      confirm: 'correct horse battery staple',
    });
    element.querySelector('form')?.dispatchEvent(new Event('submit'));
    http.expectOne('/v1/auth/signup').flush(
      {
        type: 'about:blank',
        title: 'email_taken',
        status: 409,
        detail: 'An account with that email already exists.',
        code: 'email_taken',
      },
      { status: 409, statusText: 'Conflict' },
    );
    fixture.detectChanges();

    expect(element.querySelector('[role="alert"]')?.textContent).toContain(
      'An account with that email already exists.',
    );
  });
});
