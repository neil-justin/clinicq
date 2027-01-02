import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideNativeDateAdapter } from '@angular/material/core';
import { provideRouter, Router } from '@angular/router';
import { authInterceptor } from '../../core/auth/auth.interceptor';
import { Slots } from './slots';

const routes = [{ path: 'staff/slots', component: Slots }];

describe('Staff slots page', () => {
  let http: HttpTestingController;
  let router: Router;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [Slots],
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

  beforeAll(() => {
    HTMLDialogElement.prototype.showModal = vi.fn();
    HTMLDialogElement.prototype.close = vi.fn();
  });

  afterEach(() => http.verify());

  async function render() {
    await router.navigateByUrl('/staff/slots');
    const fixture = TestBed.createComponent(Slots);
    fixture.detectChanges();
    http.expectOne('/v1/doctors').flush([
      { id: 'doc-1', fullName: 'Dr. Elena Reyes', specialty: null, bio: null, photoUrl: null },
    ]);
    return { fixture, element: fixture.nativeElement as HTMLElement };
  }

  const slot = (id: string, booked: boolean) => ({
    id,
    doctorId: 'doc-1',
    startsAtUtc: '2027-01-02T01:00:00Z',
    isBooked: booked,
    doctorName: 'Dr. Elena Reyes',
    patientName: booked ? 'Maya Santos' : null,
  });

  it('renders paginated slots and removes an open slot', async () => {
    const { fixture, element } = await render();
    const load = http.expectOne((req) => req.url === '/v1/staff/slots');
    expect(load.request.params.get('page')).toBe('1');
    expect(load.request.params.get('pageSize')).toBe('10');
    load.flush({ items: [slot('s1', true), slot('s2', false)], page: 1, pageSize: 20, total: 2 });
    fixture.detectChanges();

    expect(element.textContent).toContain('Maya Santos');
    expect(element.textContent).toContain('Open slot');
    expect(element.textContent).toContain('Page 1 of 1 · 2 total');
    element.querySelector<HTMLButtonElement>('.slots-remove')!.click();
    fixture.detectChanges();
    expect(HTMLDialogElement.prototype.showModal).toHaveBeenCalled();
    expect(element.querySelector('#remove-slot-title')?.textContent).toContain('Remove this slot?');
    http.expectNone('/v1/slots/s2');
    element.querySelector<HTMLButtonElement>('.team-revoke-dialog .btn-danger')!.click();
    const remove = http.expectOne('/v1/slots/s2');
    expect(remove.request.method).toBe('DELETE');
    remove.flush(null, { status: 204, statusText: 'No Content' });
    const reload = http.expectOne((req) => req.url === '/v1/staff/slots');
    reload.flush({ items: [slot('s1', true)], page: 1, pageSize: 20, total: 1 });
    fixture.detectChanges();

    expect(element.querySelector('.slots-remove')).toBeNull();
    expect(element.textContent).toContain('Maya Santos');
  });
});
