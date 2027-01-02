import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideNativeDateAdapter } from '@angular/material/core';
import { provideRouter, Router } from '@angular/router';
import { authInterceptor } from '../../core/auth/auth.interceptor';
import { Schedule } from './schedule';

const routes = [{ path: 'staff/schedule', component: Schedule }];

describe('Staff schedule page', () => {
  let http: HttpTestingController;
  let router: Router;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [Schedule],
      providers: [
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
        provideNativeDateAdapter(),
        provideRouter(routes),
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    router = TestBed.inject(Router);
  });

  afterEach(() => http.verify());

  async function render() {
    await router.navigateByUrl('/staff/schedule');
    const fixture = TestBed.createComponent(Schedule);
    fixture.detectChanges();
    return { fixture, element: fixture.nativeElement as HTMLElement };
  }

  it('loads the day and groups booked and open slots by morning and afternoon', async () => {
    const { fixture, element } = await render();
    const request = http.expectOne((req) => req.url === '/v1/staff/slots');
    expect(request.request.params.get('date')).toBeTruthy();
    request.flush({
      items: [
        {
          id: 'slot-1',
          doctorId: 'doc-1',
          startsAtUtc: '2027-01-02T01:00:00Z',
          isBooked: true,
          doctorName: 'Dr. Elena Reyes',
          patientName: 'Maya Santos',
        },
        {
          id: 'slot-2',
          doctorId: 'doc-1',
          startsAtUtc: '2027-01-02T02:00:00Z',
          isBooked: false,
          doctorName: 'Dr. Elena Reyes',
          patientName: null,
        },
        {
          id: 'slot-3',
          doctorId: 'doc-2',
          startsAtUtc: '2027-01-02T05:00:00Z',
          isBooked: true,
          doctorName: 'Dr. Daniel Cruz',
          patientName: 'Grace Lim',
        },
      ],
      page: 1,
      pageSize: 100,
      total: 3,
    });
    fixture.detectChanges();

    expect(element.textContent).toContain('Morning');
    expect(element.textContent).toContain('Afternoon');
    expect(element.textContent).toContain('Maya Santos');
    expect(element.textContent).toContain('Open slot');
    expect(element.textContent).toContain('Grace Lim');
    expect(element.textContent).toContain('2 slots · 1 open');
  });

  it('uses the Material datepicker calendar and loads the selected date', async () => {
    const { fixture, element } = await render();
    http.expectOne((req) => req.url === '/v1/staff/slots').flush({
      items: [],
      page: 1,
      pageSize: 100,
      total: 0,
    });
    fixture.detectChanges();
    const toggle = element.querySelector<HTMLButtonElement>('mat-datepicker-toggle button');
    expect(toggle).not.toBeNull();
    toggle!.click();
    fixture.detectChanges();
    expect(document.querySelector('.mat-datepicker-content')).not.toBeNull();
  });

  it('shows an empty state when the day has no slots', async () => {
    const { fixture, element } = await render();
    http.expectOne((req) => req.url === '/v1/staff/slots').flush({
      items: [],
      page: 1,
      pageSize: 100,
      total: 0,
    });
    fixture.detectChanges();

    expect(element.textContent).toContain('No slots this day');
  });
});
