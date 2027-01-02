import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { authInterceptor } from '../../core/auth/auth.interceptor';
import { Operations } from './operations';

const routes = [{ path: 'staff/operations', component: Operations }];

describe('Staff operations page', () => {
  let http: HttpTestingController;
  let router: Router;

  beforeEach(async () => {
    vi.useFakeTimers();
    await TestBed.configureTestingModule({
      imports: [Operations],
      providers: [
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
        provideRouter(routes),
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    router = TestBed.inject(Router);
  });

  afterEach(() => {
    http.verify();
    vi.useRealTimers();
  });

  function flushAll() {
    http.expectOne((r) => r.url === '/v1/bookings/archive/jobs').flush({ items: [], page: 1, pageSize: 100, total: 0 });
    http.expectOne((r) => r.url === '/v1/outbox/dead-letters').flush({
      items: [{ id: '018f3c2a-9b7d-7a10-b6d2-4c1f0a8e2b11', type: 'waitlist.slot_opened', attempts: 3, failedAtUtc: '2027-01-02T00:41:00Z', lastError: 'SMTP relay refused' }],
      page: 1, pageSize: 100, total: 1,
    });
    http.expectOne((r) => r.url === '/v1/payments/webhooks/dead-letters').flush({ items: [], page: 1, pageSize: 100, total: 0 });
    http.expectOne((r) => r.url === '/v1/payments/cancellation-intents').flush({ items: [], page: 1, pageSize: 100, total: 0 });
  }

  it('loads queue tabs and disables actions while replaying', async () => {
    await router.navigateByUrl('/staff/operations');
    const fixture = TestBed.createComponent(Operations);
    fixture.detectChanges();
    flushAll();
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.textContent).toContain('Waitlist notification');
    expect(element.textContent).toContain('SMTP relay refused');
    expect(element.querySelectorAll('[role="tab"]').length).toBe(4);

    const replay = element.querySelector<HTMLButtonElement>('.ops-row .btn')!;
    replay.click();
    fixture.detectChanges();
    expect(replay.disabled).toBe(true);
    const request = http.expectOne('/v1/outbox/dead-letters/018f3c2a-9b7d-7a10-b6d2-4c1f0a8e2b11/replay');
    expect(request.request.method).toBe('POST');
    request.flush(null, { status: 204, statusText: 'No Content' });
    flushAll();
  });

  it('shows per-tab empty state', async () => {
    await router.navigateByUrl('/staff/operations');
    const fixture = TestBed.createComponent(Operations);
    fixture.detectChanges();
    http.expectOne((r) => r.url === '/v1/bookings/archive/jobs').flush({ items: [], page: 1, pageSize: 100, total: 0 });
    http.expectOne((r) => r.url === '/v1/outbox/dead-letters').flush({ items: [], page: 1, pageSize: 100, total: 0 });
    http.expectOne((r) => r.url === '/v1/payments/webhooks/dead-letters').flush({ items: [], page: 1, pageSize: 100, total: 0 });
    http.expectOne((r) => r.url === '/v1/payments/cancellation-intents').flush({ items: [], page: 1, pageSize: 100, total: 0 });
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.textContent).toContain('No dead letters');
    (element.querySelector('#ops-tab-archive') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(element.textContent).toContain('No archive jobs');
  });
});
