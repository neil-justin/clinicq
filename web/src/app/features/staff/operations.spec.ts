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

  beforeAll(() => {
    HTMLDialogElement.prototype.showModal = vi.fn();
    HTMLDialogElement.prototype.close = vi.fn();
  });

  afterEach(() => http.verify());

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
    expect(HTMLDialogElement.prototype.showModal).toHaveBeenCalled();
    expect(element.querySelector('#ops-confirm-title')?.textContent).toContain('Replay waitlist notification?');
    http.expectNone('/v1/outbox/dead-letters/018f3c2a-9b7d-7a10-b6d2-4c1f0a8e2b11/replay');
    element.querySelector<HTMLButtonElement>('.team-revoke-dialog .btn-danger')!.click();
    fixture.detectChanges();
    expect(replay.disabled).toBe(true);
    const request = http.expectOne('/v1/outbox/dead-letters/018f3c2a-9b7d-7a10-b6d2-4c1f0a8e2b11/replay');
    expect(request.request.method).toBe('POST');
    request.flush(null, { status: 204, statusText: 'No Content' });
    flushAll();
  });

  it('confirms Start archive and disables it while an archive job is active', async () => {
    await router.navigateByUrl('/staff/operations');
    const fixture = TestBed.createComponent(Operations);
    fixture.detectChanges();
    http.expectOne((r) => r.url === '/v1/bookings/archive/jobs').flush({ items: [], page: 1, pageSize: 100, total: 0 });
    http.expectOne((r) => r.url === '/v1/outbox/dead-letters').flush({ items: [], page: 1, pageSize: 100, total: 0 });
    http.expectOne((r) => r.url === '/v1/payments/webhooks/dead-letters').flush({ items: [], page: 1, pageSize: 100, total: 0 });
    http.expectOne((r) => r.url === '/v1/payments/cancellation-intents').flush({ items: [], page: 1, pageSize: 100, total: 0 });
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    const start = element.querySelector<HTMLButtonElement>('.operations-head .btn')!;

    start.click();
    fixture.detectChanges();
    expect(HTMLDialogElement.prototype.showModal).toHaveBeenCalled();
    expect(element.querySelector('#ops-confirm-title')?.textContent).toContain('Start booking archive?');
    http.expectNone('/v1/bookings/archive');
    element.querySelector<HTMLButtonElement>('.team-revoke-dialog .btn-danger')!.click();
    fixture.detectChanges();
    const request = http.expectOne('/v1/bookings/archive');
    expect(request.request.method).toBe('POST');
    expect(start.disabled).toBe(true);
    request.flush({ jobs: [{ id: 'job-1', monthStartUtc: '2026-10-01T00:00:00Z', status: 'pending', totalRows: 1, movedRows: 0, requestedAtUtc: '2027-01-02T00:00:00Z', startedAtUtc: null, completedAtUtc: null, error: null }] }, { status: 202, statusText: 'Accepted' });
    flushAll();
    fixture.detectChanges();
    expect(element.textContent).toContain('1 archive job queued.');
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
