import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { authInterceptor } from '../../core/auth/auth.interceptor';
import { Bookings } from './bookings';

const routes = [{ path: 'staff/bookings', component: Bookings }];

describe('Staff bookings page', () => {
  let http: HttpTestingController;
  let router: Router;

  beforeEach(async () => {
    vi.useFakeTimers();
    await TestBed.configureTestingModule({
      imports: [Bookings],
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

  it('groups bookings by clinic day and paginates ten per page', async () => {
    await router.navigateByUrl('/staff/bookings');
    const fixture = TestBed.createComponent(Bookings);
    fixture.detectChanges();
    const request = http.expectOne((req) => req.url === '/v1/bookings');
    expect(request.request.params.get('pageSize')).toBe('10');
    request.flush({
      items: [
        { id: 'b1', slotId: 's1', patientId: 'p1', createdAtUtc: '2027-01-01T00:00:00Z', slotStartsAtUtc: '2027-01-02T01:00:00Z', version: 1, patientName: 'Maya Santos', doctorName: 'Dr. Elena Reyes' },
        { id: 'b2', slotId: 's2', patientId: 'p2', createdAtUtc: '2027-01-01T00:00:00Z', slotStartsAtUtc: '2027-01-02T02:00:00Z', version: 1, patientName: 'Noah Villanueva', doctorName: 'Dr. Elena Reyes' },
        { id: 'b3', slotId: 's3', patientId: 'p3', createdAtUtc: '2026-12-30T00:00:00Z', slotStartsAtUtc: '2026-12-31T02:00:00Z', version: 1, patientName: 'Grace Lim', doctorName: 'Dr. Daniel Cruz' },
      ],
      page: 1,
      pageSize: 10,
      total: 48,
    });
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.querySelectorAll('.booking-day').length).toBe(2);
    expect(element.textContent).toContain('2 bookings');
    expect(element.textContent).toContain('Maya Santos');
    expect(element.textContent).toContain('Past');
    expect(element.textContent).toContain('Page 1 of 5 · 48 total');
  });

  it('keeps a revealed skeleton visible for the minimum hold after data arrives', async () => {
    await router.navigateByUrl('/staff/bookings');
    const fixture = TestBed.createComponent(Bookings);
    fixture.detectChanges();
    const request = http.expectOne((req) => req.url === '/v1/bookings');
    vi.advanceTimersByTime(200);
    request.flush({
      items: [
        { id: 'b1', slotId: 's1', patientId: 'p1', createdAtUtc: '2027-01-01T00:00:00Z', slotStartsAtUtc: '2027-01-02T01:00:00Z', version: 1, patientName: 'Maya Santos', doctorName: 'Dr. Elena Reyes' },
      ],
      page: 1,
      pageSize: 10,
      total: 1,
    });
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.querySelector('.loading-skeleton')).not.toBeNull();
    expect(element.textContent).not.toContain('Maya Santos');

    vi.advanceTimersByTime(200);
    fixture.detectChanges();

    expect(element.querySelector('.loading-skeleton')).toBeNull();
    expect(element.textContent).toContain('Maya Santos');
  });
});
