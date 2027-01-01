import { HttpClient, HttpErrorResponse, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { firstValueFrom } from 'rxjs';
import { serviceRetryInterceptor } from './service-retry.interceptor';

describe('service retry interceptor', () => {
  let client: HttpClient;
  let http: HttpTestingController;

  beforeEach(() => {
    vi.useFakeTimers();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([serviceRetryInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    client = TestBed.inject(HttpClient);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    http.verify();
    vi.useRealTimers();
  });

  it('retries a safe read after the API is reported unavailable', async () => {
    const result = firstValueFrom(client.get('/v1/doctors'));
    http
      .expectOne('/v1/doctors')
      .flush({ code: 'upstream_unavailable' }, { status: 502, statusText: 'Bad Gateway' });

    await vi.advanceTimersByTimeAsync(4_000);
    http.expectOne('/v1/doctors').flush([{ id: 'doctor-1' }]);

    await expect(result).resolves.toEqual([{ id: 'doctor-1' }]);
  });

  it('never replays a write', async () => {
    const result = firstValueFrom(client.post('/v1/waitlist', {})).catch((error) => error);
    http
      .expectOne('/v1/waitlist')
      .flush({ code: 'upstream_unavailable' }, { status: 502, statusText: 'Bad Gateway' });

    await vi.advanceTimersByTimeAsync(10_000);
    const error = await result;

    expect(error).toBeInstanceOf(HttpErrorResponse);
    expect((error as HttpErrorResponse).status).toBe(502);
    http.expectNone('/v1/waitlist');
  });

  it('retries sign-in when BFF confirms credentials were not sent', async () => {
    const result = firstValueFrom(
      client.post('/bff/auth/login', { email: 'ana@example.test', password: 'secret' }),
    );
    http
      .expectOne('/bff/auth/login')
      .flush({ code: 'service_not_ready' }, { status: 503, statusText: 'Service Unavailable' });

    await vi.advanceTimersByTimeAsync(4_000);
    http.expectOne('/bff/auth/login').flush({ authenticated: true, role: 'patient' });

    await expect(result).resolves.toEqual({ authenticated: true, role: 'patient' });
  });

  it('does not retry sign-in after an ambiguous upstream failure', async () => {
    const result = firstValueFrom(
      client.post('/bff/auth/login', { email: 'ana@example.test', password: 'secret' }),
    ).catch((error) => error);
    http
      .expectOne('/bff/auth/login')
      .flush({ code: 'upstream_unavailable' }, { status: 502, statusText: 'Bad Gateway' });

    await vi.advanceTimersByTimeAsync(10_000);
    const error = await result;

    expect((error as HttpErrorResponse).status).toBe(502);
    http.expectNone('/bff/auth/login');
  });

  it('does not retry a real API rejection', async () => {
    const result = firstValueFrom(client.get('/v1/doctors')).catch((error) => error);
    http
      .expectOne('/v1/doctors')
      .flush({ code: 'invalid_date' }, { status: 400, statusText: 'Bad Request' });

    await vi.advanceTimersByTimeAsync(10_000);
    const error = await result;

    expect((error as HttpErrorResponse).status).toBe(400);
    http.expectNone('/v1/doctors');
  });
});
