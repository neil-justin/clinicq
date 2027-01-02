import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { authInterceptor } from '../../core/auth/auth.interceptor';
import { Waitlist } from './waitlist';

const routes = [{ path: 'staff/waitlist', component: Waitlist }];

describe('Staff waitlist page', () => {
  let http: HttpTestingController;
  let router: Router;

  beforeEach(async () => {
    vi.useFakeTimers();
    await TestBed.configureTestingModule({
      imports: [Waitlist],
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

  it('groups entries under doctors, sorts by position and paginates ten per page', async () => {
    await router.navigateByUrl('/staff/waitlist');
    const fixture = TestBed.createComponent(Waitlist);
    fixture.detectChanges();
    const request = http.expectOne((req) => req.url === '/v1/waitlist');
    expect(request.request.params.get('pageSize')).toBe('10');
    request.flush({
      items: [
        { id: 'w1', patientId: 'p1', doctorId: 'd1', createdAtUtc: '2027-01-02T00:00:00Z', patientName: 'Maya Santos', doctorName: 'Dr. Elena Reyes', position: 2 },
        { id: 'w2', patientId: 'p2', doctorId: 'd1', createdAtUtc: '2027-01-01T00:00:00Z', patientName: 'Noah Villanueva', doctorName: 'Dr. Elena Reyes', position: 1 },
        { id: 'w3', patientId: 'p3', doctorId: 'd2', createdAtUtc: '2026-12-31T00:00:00Z', patientName: 'Liza Mendoza', doctorName: 'Dr. Daniel Cruz', position: 1 },
      ],
      page: 1,
      pageSize: 10,
      total: 24,
    });
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    const groups = element.querySelectorAll('.staff-waitlist-group');

    expect(groups.length).toBe(2);
    expect(groups[0].textContent).toContain('Dr. Elena Reyes');
    expect(groups[0].querySelectorAll('.staff-waitlist-row')[0].textContent).toContain('Noah Villanueva');
    expect(groups[0].querySelectorAll('.staff-waitlist-row')[0].textContent).toContain('#1');
    expect(element.textContent).toContain('Page 1 of 3 · 24 total');
  });
});
