import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { firstValueFrom } from 'rxjs';
import { ServiceWakeStatus, serviceWakeInterceptor } from './service-wake-status';

describe('service wake status', () => {
  let status: ServiceWakeStatus;
  let client: HttpClient;
  let http: HttpTestingController;

  beforeEach(() => {
    vi.useFakeTimers();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([serviceWakeInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    status = TestBed.inject(ServiceWakeStatus);
    client = TestBed.inject(HttpClient);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    http.verify();
    vi.useRealTimers();
  });

  it('shows the waking notice only when an API request stays pending', async () => {
    const pending = firstValueFrom(client.get('/v1/doctors'));
    const request = http.expectOne('/v1/doctors');

    await vi.advanceTimersByTimeAsync(1_499);
    expect(status.waking()).toBe(false);
    await vi.advanceTimersByTimeAsync(1);
    expect(status.waking()).toBe(true);

    request.flush([]);
    await pending;
    expect(status.waking()).toBe(false);
    expect(status.visible()).toBe(true);
    expect(status.leaving()).toBe(true);

    await vi.advanceTimersByTimeAsync(159);
    expect(status.visible()).toBe(true);
    await vi.advanceTimersByTimeAsync(1);
    expect(status.visible()).toBe(false);
    expect(status.leaving()).toBe(false);
  });

  it('stays visible until every slow request finishes', async () => {
    const first = firstValueFrom(client.get('/v1/doctors'));
    const second = firstValueFrom(client.get('/v1/services'));
    const firstRequest = http.expectOne('/v1/doctors');
    const secondRequest = http.expectOne('/v1/services');
    await vi.advanceTimersByTimeAsync(1_500);

    firstRequest.flush([]);
    await first;
    expect(status.waking()).toBe(true);
    expect(status.visible()).toBe(true);

    secondRequest.flush([]);
    await second;
    expect(status.waking()).toBe(false);
    expect(status.leaving()).toBe(true);
    await vi.advanceTimersByTimeAsync(160);
    expect(status.visible()).toBe(false);
  });

  it('does not show the notice for a request that finishes promptly', async () => {
    const pending = firstValueFrom(client.get('/v1/doctors'));
    const request = http.expectOne('/v1/doctors');

    request.flush([]);
    await pending;
    await vi.advanceTimersByTimeAsync(5_000);

    expect(status.waking()).toBe(false);
  });
});
