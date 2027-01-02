import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { routes } from '../../app.routes';
import { API_BASE_URL } from '../api/api-base-url';
import { apiBaseUrlInterceptor } from '../api/api-base-url.interceptor';
import { AuthSession, SessionInfo } from './auth-session';
import { authInterceptor } from './auth.interceptor';
import { postLoginDestination, safeReturnUrl } from './return-url';

const patientSession: SessionInfo = {
  authenticated: true,
  role: 'patient',
  expiresAtUtc: '2026-12-30T12:15:00Z',
  refreshTokenExpiresAtUtc: '2027-01-29T12:00:00Z',
  csrfToken: 'csrf-token',
};

describe('AuthSession and auth interceptor', () => {
  let session: AuthSession;
  let http: HttpTestingController;
  let router: Router;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([authInterceptor, apiBaseUrlInterceptor])),
        provideHttpClientTesting(),
        provideRouter(routes),
      ],
    });
    session = TestBed.inject(AuthSession);
    http = TestBed.inject(HttpTestingController);
    router = TestBed.inject(Router);
  });

  afterEach(() => http.verify());

  it('restores the session from the BFF and keeps tokens out of browser APIs', async () => {
    const loaded = session.ensureLoaded();
    http.expectOne('/bff/session').flush(patientSession);
    await loaded;

    expect(session.authenticated()).toBe(true);
    expect(session.role()).toBe('patient');
    expect(session.csrfToken()).toBe('csrf-token');
    expect(window.localStorage.length).toBe(0);
    expect(window.sessionStorage.length).toBe(0);
  });

  it('logs in through the BFF and attaches CSRF to later mutations', async () => {
    const login = firstValueFrom(
      session.login({ email: 'ana@example.test', password: 'correct horse battery staple' }),
    );
    const loginRequest = http.expectOne('/bff/auth/login');
    expect(loginRequest.request.method).toBe('POST');
    loginRequest.flush(patientSession);
    await expect(login).resolves.toEqual(patientSession);

    const logout = firstValueFrom(session.logout());
    const logoutRequest = http.expectOne('/bff/auth/logout');
    expect(logoutRequest.request.headers.get('X-CSRF-Token')).toBe('csrf-token');
    logoutRequest.flush(null);
    await logout;

    expect(session.authenticated()).toBe(false);
  });

  it('restores an admin session as staff-area access', async () => {
    const loaded = session.ensureLoaded();
    http.expectOne('/bff/session').flush({ ...patientSession, role: 'admin' });
    await loaded;

    expect(session.role()).toBe('admin');
    expect(session.isStaff()).toBe(true);
    expect(session.isAdmin()).toBe(true);
    expect(session.isPatient()).toBe(false);
  });

  it('clears the session and returns to login with returnUrl on a 401 from the API', async () => {
    const loaded = session.ensureLoaded();
    http.expectOne('/bff/session').flush(patientSession);
    await loaded;
    await router.navigateByUrl('/account');
    const navigate = vi.spyOn(router, 'navigate').mockResolvedValue(true);

    const client = TestBed.inject(HttpClient);
    const requestPromise = firstValueFrom(client.get('/v1/patients/me'));
    const apiRequest = http.expectOne('/v1/patients/me');
    apiRequest.flush(
      { type: 'about:blank', title: 'unauthenticated', status: 401, code: 'unauthenticated' },
      { status: 401, statusText: 'Unauthorized' },
    );

    await expect(requestPromise).rejects.toMatchObject({ status: 401 });
    expect(session.authenticated()).toBe(false);
    expect(navigate).toHaveBeenCalledWith(['/login'], {
      queryParams: { returnUrl: '/account' },
    });
  });

  it('exchanges a Google ID token through the BFF without storing tokens', async () => {
    const login = firstValueFrom(session.googleSignIn('fake-google-token'));
    const request = http.expectOne('/bff/auth/google');
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual({ idToken: 'fake-google-token' });
    request.flush(patientSession);
    await expect(login).resolves.toEqual(patientSession);
    expect(session.authenticated()).toBe(true);
    expect(window.localStorage.length).toBe(0);
    expect(window.sessionStorage.length).toBe(0);
  });

  it('refreshes the session through the BFF and clears it when refresh is rejected', async () => {
    const loaded = session.ensureLoaded();
    http.expectOne('/bff/session').flush(patientSession);
    await loaded;

    const refreshed = firstValueFrom(session.refresh());
    const refreshRequest = http.expectOne('/bff/auth/refresh');
    expect(refreshRequest.request.method).toBe('POST');
    expect(refreshRequest.request.headers.get('X-CSRF-Token')).toBe('csrf-token');
    refreshRequest.flush({ ...patientSession, expiresAtUtc: '2026-12-30T12:30:00Z' });
    await expect(refreshed).resolves.toMatchObject({ expiresAtUtc: '2026-12-30T12:30:00Z' });

    const rejected = firstValueFrom(session.refresh());
    http
      .expectOne('/bff/auth/refresh')
      .flush(
        { type: 'about:blank', title: 'session_expired', status: 401, code: 'session_expired' },
        { status: 401, statusText: 'Unauthorized' },
      );
    await expect(rejected).rejects.toMatchObject({ code: 'session_expired' });
    expect(session.authenticated()).toBe(false);
  });

  it('retries once when the BFF refresh is unavailable and keeps the session', async () => {
    const loaded = session.ensureLoaded();
    http.expectOne('/bff/session').flush(patientSession);
    await loaded;

    const client = TestBed.inject(HttpClient);
    const request = firstValueFrom(client.get('/v1/doctors'));
    const first = http.expectOne('/v1/doctors');
    first.flush(
      {
        type: 'about:blank',
        title: 'session_refresh_unavailable',
        status: 502,
        code: 'session_refresh_unavailable',
      },
      { status: 502, statusText: 'Bad Gateway' },
    );
    const second = http.expectOne('/v1/doctors');
    second.flush([{ id: 'doctor-1' }]);
    await expect(request).resolves.toEqual([{ id: 'doctor-1' }]);
    expect(session.authenticated()).toBe(true);
  });

  it('adds CSRF before prefixing a same-origin relative API path', async () => {
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([authInterceptor, apiBaseUrlInterceptor])),
        provideHttpClientTesting(),
        { provide: API_BASE_URL, useValue: 'https://api.example.test/' },
      ],
    });
    const scopedSession = TestBed.inject(AuthSession);
    const scopedHttp = TestBed.inject(HttpTestingController);
    const login = firstValueFrom(scopedSession.login({ email: 'a@b.test', password: 'x' }));
    scopedHttp.expectOne('/bff/auth/login').flush(patientSession);
    await login;

    const client = TestBed.inject(HttpClient);
    const request = firstValueFrom(client.post('/v1/bookings', { slotId: 'slot-1' }));
    const apiRequest = scopedHttp.expectOne('https://api.example.test/v1/bookings');
    expect(apiRequest.request.headers.get('X-CSRF-Token')).toBe('csrf-token');
    apiRequest.flush({});
    await request;
    scopedHttp.verify();
  });
});

describe('safe return URLs', () => {
  it('rejects external, protocol-relative and role-crossing destinations', () => {
    expect(safeReturnUrl('https://evil.example/phish', 'patient')).toBeNull();
    expect(safeReturnUrl('//evil.example/phish', 'patient')).toBeNull();
    expect(safeReturnUrl('/\\evil.example', 'patient')).toBeNull();
    expect(safeReturnUrl('/staff/bookings', 'patient')).toBeNull();
    expect(safeReturnUrl('/account', 'staff')).toBeNull();
    expect(safeReturnUrl('/account', 'admin')).toBeNull();
    expect(safeReturnUrl('/login', 'patient')).toBeNull();
    expect(safeReturnUrl('/account?tab=export', 'patient')).toBe('/account?tab=export');
    expect(safeReturnUrl('/staff/bookings?page=2', 'staff')).toBe('/staff/bookings?page=2');
    expect(safeReturnUrl('/staff/team', 'admin')).toBe('/staff/team');
  });

  it('falls back to the role landing page', () => {
    expect(postLoginDestination('/staff/bookings', 'staff')).toBe('/staff/bookings');
    expect(postLoginDestination('/staff/team', 'admin')).toBe('/staff/team');
    expect(postLoginDestination('/staff/bookings', 'patient')).toBe('/find-care');
    expect(postLoginDestination(null, 'staff')).toBe('/staff/schedule');
    expect(postLoginDestination(null, 'admin')).toBe('/staff/schedule');
    expect(postLoginDestination('//evil.example', 'patient')).toBe('/find-care');
  });
});
