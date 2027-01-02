import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { authInterceptor } from '../../core/auth/auth.interceptor';
import { Payments } from './payments';

const routes = [{ path: 'staff/payments', component: Payments }];

describe('Staff payments page', () => {
  let http: HttpTestingController;
  let router: Router;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [Payments],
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

  it('groups payments by slot day, hides zero refunds and refunds the remaining balance', async () => {
    await router.navigateByUrl('/staff/payments');
    const fixture = TestBed.createComponent(Payments);
    fixture.detectChanges();
    const load = http.expectOne((req) => req.url === '/v1/payments');
    expect(load.request.params.get('pageSize')).toBe('10');
    const base = { bookingId: 'b1', patientId: 'p1', currency: 'PHP', checkoutUrl: null, providerSessionId: null, createdAtUtc: '2027-01-01T00:00:00Z', paidAtUtc: null, slotStartsAtUtc: '2027-01-02T01:00:00Z' };
    load.flush({
      items: [
        { ...base, id: 'pay1', patientId: 'p1', patientName: 'Maya Santos', status: 'paid', amountCentavos: 50000, refundedCentavos: 0 },
        { ...base, id: 'pay2', patientId: 'p2', patientName: 'Grace Lim', status: 'refunded', amountCentavos: 50000, refundedCentavos: 50000 },
      ],
      page: 1, pageSize: 10, total: 24,
    });
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.querySelectorAll('.payment-day').length).toBe(1);
    expect(element.textContent).toContain('Maya Santos');
    expect(element.textContent).toContain('₱500.00 refunded');
    expect(element.textContent).not.toContain('₱0.00 refunded');
    expect(element.querySelectorAll('.payment-refund').length).toBe(1);

    element.querySelector<HTMLButtonElement>('.payment-refund')!.click();
    fixture.detectChanges();
    expect(HTMLDialogElement.prototype.showModal).toHaveBeenCalled();
    expect(element.querySelector('#refund-title')?.textContent).toContain('Refund remaining balance?');
    http.expectNone('/v1/payments/pay1/refunds');
    element.querySelector<HTMLButtonElement>('.team-revoke-dialog .btn-danger')!.click();
    fixture.detectChanges();
    const refund = http.expectOne('/v1/payments/pay1/refunds');
    expect(refund.request.headers.get('Idempotency-Key')).toBeTruthy();
    expect(refund.request.body).toEqual({ amountCentavos: 50000 });
    expect(element.querySelector<HTMLButtonElement>('.payment-refund')!.disabled).toBe(true);
    refund.flush({});
    http.expectOne((req) => req.url === '/v1/payments').flush({ items: [], page: 1, pageSize: 10, total: 0 });
  });
});
