import { provideHttpClient, withInterceptors } from '@angular/common/http';
import {
  HttpTestingController,
  provideHttpClientTesting,
  TestRequest,
} from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Observable, firstValueFrom } from 'rxjs';
import { API_BASE_URL } from './api-base-url';
import { apiBaseUrlInterceptor } from './api-base-url.interceptor';
import { ApiError, ClinicApi, PageQuery, parseRetryAfter, toApiError } from './clinic-api';

describe('ClinicApi', () => {
  let api: ClinicApi;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([apiBaseUrlInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    api = TestBed.inject(ClinicApi);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    http.verify();
  });

  it('loads discovery and the patient profile through generated operation paths', async () => {
    const doctors = firstValueFrom(api.getDoctors());
    const doctorsRequest = http.expectOne('/v1/doctors');
    expect(doctorsRequest.request.method).toBe('GET');
    expect(doctorsRequest.request.headers.get('Accept')).toBe('application/json');
    doctorsRequest.flush([{ id: 'doctor-1', fullName: 'Dr. Maria Santos' }]);
    await expect(doctors).resolves.toEqual([{ id: 'doctor-1', fullName: 'Dr. Maria Santos' }]);

    const services = firstValueFrom(api.getServices());
    const servicesRequest = http.expectOne('/v1/services');
    servicesRequest.flush([{ id: 'service-1', name: 'General consultation', durationMinutes: 30 }]);
    await expect(services).resolves.toEqual([
      { id: 'service-1', name: 'General consultation', durationMinutes: 30 },
    ]);

    const profile = firstValueFrom(api.getMyProfile());
    const profileRequest = http.expectOne('/v1/patients/me');
    profileRequest.flush({ id: 'patient-1', name: 'Ana Cruz', email: 'ana@example.test' });
    await expect(profile).resolves.toEqual({
      id: 'patient-1',
      name: 'Ana Cruz',
      email: 'ana@example.test',
    });
  });

  it('calls account lifecycle endpoints from the generated client', async () => {
    const signup = firstValueFrom(
      api.signup({
        name: 'Ana Cruz',
        email: 'ana@example.test',
        password: 'correct horse battery staple',
      }),
    );
    const signupRequest = http.expectOne('/v1/auth/signup');
    expect(signupRequest.request.method).toBe('POST');
    signupRequest.flush({ status: 'verification_sent' }, { status: 202, statusText: 'Accepted' });
    await expect(signup).resolves.toEqual({ status: 'verification_sent' });

    const verify = firstValueFrom(api.verifyEmail('verify-token'));
    const verifyRequest = http.expectOne('/v1/auth/verify-email');
    expect(verifyRequest.request.body).toEqual({ token: 'verify-token' });
    verifyRequest.flush(null, { status: 204, statusText: 'No Content' });
    await expect(verify).resolves.toBeUndefined();

    const resend = firstValueFrom(api.resendVerification('ana@example.test'));
    const resendRequest = http.expectOne('/v1/auth/resend-verification');
    expect(resendRequest.request.body).toEqual({ email: 'ana@example.test' });
    resendRequest.flush({ status: 'verification_sent' }, { status: 202, statusText: 'Accepted' });
    await expect(resend).resolves.toEqual({ status: 'verification_sent' });

    const forgot = firstValueFrom(api.forgotPassword('ana@example.test'));
    const forgotRequest = http.expectOne('/v1/auth/forgot-password');
    expect(forgotRequest.request.body).toEqual({ email: 'ana@example.test' });
    forgotRequest.flush({ status: 'reset_requested' }, { status: 202, statusText: 'Accepted' });
    await expect(forgot).resolves.toEqual({ status: 'reset_requested' });

    const reset = firstValueFrom(
      api.resetPassword('reset-token', 'a brand new correct horse phrase'),
    );
    const resetRequest = http.expectOne('/v1/auth/reset-password');
    expect(resetRequest.request.body).toEqual({
      token: 'reset-token',
      newPassword: 'a brand new correct horse phrase',
    });
    resetRequest.flush(null, { status: 204, statusText: 'No Content' });
    await expect(reset).resolves.toBeUndefined();
  });

  it('requests paginated patient and staff lists with typed page parameters', async () => {
    const cases: ReadonlyArray<readonly [string, (query: PageQuery) => Observable<unknown>]> = [
      ['/v1/bookings', (query) => api.listBookings(query)],
      ['/v1/waitlist', (query) => api.listWaitlist(query)],
      ['/v1/payments', (query) => api.listPayments(query)],
      ['/v1/staff/slots', (query) => api.listStaffSlots(query)],
      ['/v1/bookings/archive/jobs', (query) => api.listBookingArchiveJobs(query)],
      ['/v1/outbox/dead-letters', (query) => api.listOutboxDeadLetters(query)],
      ['/v1/payments/webhooks/dead-letters', (query) => api.listPaymentWebhookDeadLetters(query)],
      ['/v1/payments/cancellation-intents', (query) => api.listPaymentCancellationIntents(query)],
    ];

    for (const [path, load] of cases) {
      const page = firstValueFrom(load({ page: 2, pageSize: 50 }));
      const request = http.expectOne((candidate) => candidate.url === path);
      expect(request.request.method).toBe('GET');
      expect(request.request.params.get('page')).toBe('2');
      expect(request.request.params.get('pageSize')).toBe('50');
      request.flush({ items: [], page: 2, pageSize: 50, total: 0 });
      await expect(page).resolves.toMatchObject({ items: [], page: 2, pageSize: 50, total: 0 });
    }
  });

  it('sends slot filters and exposes ETag, cache and version headers', async () => {
    const slots = firstValueFrom(
      api.searchSlots({
        date: '2026-01-05',
        doctorId: '11111111-1111-1111-1111-111111111111',
        page: 2,
        pageSize: 20,
        minVersion: 7,
        ifNoneMatch: '"7"',
      }),
    );

    const request = http.expectOne((candidate) => candidate.url === '/v1/slots');
    expect(request.request.method).toBe('GET');
    expect(request.request.params.get('date')).toBe('2026-01-05');
    expect(request.request.params.get('doctorId')).toBe('11111111-1111-1111-1111-111111111111');
    expect(request.request.params.get('page')).toBe('2');
    expect(request.request.params.get('pageSize')).toBe('20');
    expect(request.request.params.get('minVersion')).toBe('7');
    expect(request.request.headers.get('If-None-Match')).toBe('"7"');

    request.flush(
      {
        items: [
          {
            id: 'slot-1',
            doctorId: '11111111-1111-1111-1111-111111111111',
            startsAtUtc: '2026-01-05T01:00:00Z',
          },
        ],
        page: 2,
        pageSize: 20,
        total: 21,
      },
      { headers: { ETag: '"7"', 'X-Slot-Version': '7', 'X-Cache': 'HIT' } },
    );

    await expect(slots).resolves.toMatchObject({
      notModified: false,
      items: [{ id: 'slot-1' }],
      page: 2,
      pageSize: 20,
      total: 21,
      etag: '"7"',
      version: 7,
      cacheStatus: 'HIT',
    });
  });

  it('turns a conditional slot search 304 into a not-modified result', async () => {
    const slots = firstValueFrom(
      api.searchSlots({ date: '2026-01-05', ifNoneMatch: '"7"', page: 2, pageSize: 10 }),
    );
    const request = http.expectOne((candidate) => candidate.url === '/v1/slots');
    request.flush(null, {
      status: 304,
      statusText: 'Not Modified',
      headers: { ETag: '"7"', 'X-Slot-Version': '7', 'X-Cache': 'HIT' },
    });

    await expect(slots).resolves.toEqual({
      notModified: true,
      items: [],
      page: 2,
      pageSize: 10,
      total: 0,
      etag: '"7"',
      version: 7,
      cacheStatus: 'HIT',
    });
  });

  it('rejects a slot response older than the requested minVersion as retracted', async () => {
    const slots = firstValueFrom(api.searchSlots({ date: '2026-01-05', minVersion: 8 }));
    const request = http.expectOne((candidate) => candidate.url === '/v1/slots');
    request.flush(
      { items: [], page: 1, pageSize: 20, total: 0 },
      { headers: { ETag: '"7"', 'X-Slot-Version': '7', 'X-Cache': 'HIT' } },
    );

    const error = await slots.catch((reason: unknown) => reason);
    expect(error).toBeInstanceOf(ApiError);
    expect(error).toMatchObject({
      kind: 'version-retracted',
      status: 200,
      code: 'slot_version_retracted',
      detail: 'Server returned slot version 7, older than required version 8.',
      retryable: false,
    });
  });

  it('maps ProblemDetails errors and Retry-After into ApiError', async () => {
    const bookings = firstValueFrom(api.listBookings());
    const rateLimited = http.expectOne('/v1/bookings');
    expect(rateLimited.request.params.has('page')).toBe(false);
    rateLimited.flush(
      {
        type: 'about:blank',
        title: 'too many requests',
        status: 429,
        detail: 'Slow down.',
        code: 'rate_limited',
      },
      { status: 429, statusText: 'Too Many Requests', headers: { 'Retry-After': '30' } },
    );

    const error = await bookings.catch((reason: unknown) => reason);
    expect(error).toBeInstanceOf(ApiError);
    expect(error).toMatchObject({
      kind: 'http',
      status: 429,
      code: 'rate_limited',
      title: 'too many requests',
      detail: 'Slow down.',
      retryAfterSeconds: 30,
      retryable: true,
    });
  });

  it('maps a malformed non-problem error body into a stable ApiError', async () => {
    const profile = firstValueFrom(api.getMyProfile());
    const request = http.expectOne('/v1/patients/me');
    request.flush('upstream unavailable', { status: 503, statusText: 'Service Unavailable' });

    const error = await profile.catch((reason: unknown) => reason);
    expect(error).toMatchObject({
      kind: 'http',
      status: 503,
      code: 'http_503',
      title: 'Service Unavailable',
      detail: 'upstream unavailable',
      retryable: true,
    });
  });

  it('does not expose an upstream HTML 502 page as error detail', async () => {
    const profile = firstValueFrom(api.getMyProfile());
    const request = http.expectOne('/v1/patients/me');
    request.flush('<!DOCTYPE html><html><body>502 Bad Gateway</body></html>', {
      status: 502,
      statusText: 'Bad Gateway',
    });

    const error = await profile.catch((reason: unknown) => reason);
    expect(error).toMatchObject({
      kind: 'http',
      status: 502,
      code: 'http_502',
      title: 'Bad Gateway',
      detail: null,
      retryable: true,
    });
  });

  it('maps transport failures to a retryable network ApiError', async () => {
    const doctors = firstValueFrom(api.getDoctors());
    const request = http.expectOne('/v1/doctors');
    request.error(new ProgressEvent('error'));

    const error = await doctors.catch((reason: unknown) => reason);
    expect(error).toMatchObject({
      kind: 'network',
      status: 0,
      code: 'network_error',
      retryable: true,
    });
  });

  it('records Deprecation and Sunset headers as a version notice', async () => {
    const doctors = firstValueFrom(api.getDoctors());
    const request = http.expectOne('/v1/doctors');
    const sunset = 'Wed, 30 Jun 2027 00:00:00 GMT';
    request.flush([], {
      headers: { Deprecation: '@1814313600', Sunset: sunset },
    });
    await doctors;

    expect(api.versionNotice()).toEqual({
      deprecation: '@1814313600',
      sunset: new Date(sunset),
      sunsetHeader: sunset,
      retired: false,
    });
  });

  it('handles an HTTP 410 retracted version as a non-retryable ApiError', async () => {
    const doctors = firstValueFrom(api.getDoctors());
    const request = http.expectOne('/v1/doctors');
    request.flush(
      {
        type: 'about:blank',
        title: 'version retracted',
        status: 410,
        detail: 'API v1 has been retired. Upgrade the client.',
        code: 'version_retracted',
      },
      { status: 410, statusText: 'Gone' },
    );

    const error = await doctors.catch((reason: unknown) => reason);
    expect(error).toBeInstanceOf(ApiError);
    expect(error).toMatchObject({
      kind: 'version-retracted',
      status: 410,
      code: 'version_retracted',
      retryable: false,
    });
    expect(api.versionNotice()).toEqual({
      deprecation: null,
      sunset: null,
      sunsetHeader: null,
      retired: true,
    });
  });

  it('accepts seconds and HTTP dates in Retry-After, rejecting junk', () => {
    const now = Date.parse('2026-01-05T00:00:00Z');
    expect(parseRetryAfter('120', now)).toBe(120);
    expect(parseRetryAfter('Mon, 05 Jan 2026 00:02:00 GMT', now)).toBe(120);
    expect(parseRetryAfter('not-a-date', now)).toBeNull();
    expect(parseRetryAfter(null, now)).toBeNull();
  });

  it('derives a code from ProblemDetails title when the server omits code', async () => {
    const doctors = firstValueFrom(api.getDoctors());
    const request = http.expectOne('/v1/doctors');
    request.flush(
      { title: 'Service Unavailable', status: 503, detail: 'Try again later.' },
      { status: 503, statusText: 'Service Unavailable' },
    );

    const error = await doctors.catch((reason: unknown) => reason);
    expect(error).toMatchObject({
      kind: 'http',
      status: 503,
      code: 'service_unavailable',
      detail: 'Try again later.',
      retryable: true,
    });
  });

  it('normalizes non-HTTP failures into a network ApiError', () => {
    expect(toApiError(new Error('offline'))).toMatchObject({
      kind: 'network',
      status: 0,
      code: 'network_error',
      detail: 'offline',
    });
  });
});

describe('ClinicApi with configured API_BASE_URL', () => {
  let api: ClinicApi;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([apiBaseUrlInterceptor])),
        provideHttpClientTesting(),
        { provide: API_BASE_URL, useValue: 'https://api.example.test/' },
      ],
    });
    api = TestBed.inject(ClinicApi);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    http.verify();
  });

  it('prefixes generated paths and avoids a double slash', async () => {
    const doctors = firstValueFrom(api.getDoctors());
    const request = http.expectOne('https://api.example.test/v1/doctors');
    request.flush([]);
    await expect(doctors).resolves.toEqual([]);
  });
});
