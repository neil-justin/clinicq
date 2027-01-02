import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { authInterceptor } from '../../core/auth/auth.interceptor';
import { invitationExpiry } from './team';
import { Team } from './team';

const routes = [{ path: 'staff/team', component: Team }];
const now = Date.now();
const future = new Date(now + 3 * 86_400_000).toISOString();
const past = new Date(now - 2 * 86_400_000).toISOString();

function invitation(overrides: Record<string, unknown> = {}) {
  return {
    id: 'inv-1',
    email: 'ana.lim@clinic.example',
    role: 'staff',
    createdAtUtc: new Date(now - 86_400_000).toISOString(),
    expiresAtUtc: future,
    ...overrides,
  };
}

describe('Team page', () => {
  let http: HttpTestingController;
  let router: Router;

  beforeAll(() => {
    HTMLDialogElement.prototype.showModal = vi.fn();
    HTMLDialogElement.prototype.close = vi.fn();
  });

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [Team],
      providers: [
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
        provideRouter(routes),
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    router = TestBed.inject(Router);
  });

  afterEach(() => http.verify());

  async function render() {
    await router.navigateByUrl('/staff/team');
    const fixture = TestBed.createComponent(Team);
    fixture.detectChanges();
    return { fixture, element: fixture.nativeElement as HTMLElement };
  }

  it('renders pending invitations and the expired summary', async () => {
    const { fixture, element } = await render();
    http.expectOne('/v1/staff/invitations').flush([
      invitation(),
      invitation({
        id: 'inv-2',
        email: 'joy.cruz@clinic.example',
        role: 'admin',
        expiresAtUtc: past,
      }),
    ]);
    fixture.detectChanges();

    expect(element.textContent).toContain('ana.lim@clinic.example');
    expect(element.textContent).toContain('Admin');
    expect(element.textContent).toContain('Expired 2 days ago');
    expect(element.textContent).toContain('1 current · 1 expired');
    expect(element.querySelector('.team-count')?.textContent?.trim()).toBe('2');
  });

  it('shows the empty state when there are no pending invitations', async () => {
    const { fixture, element } = await render();
    http.expectOne('/v1/staff/invitations').flush([]);
    fixture.detectChanges();

    expect(element.textContent).toContain('No pending invitations');
    expect(element.querySelector('.team-row')).toBeNull();
  });

  it('validates the invite form before sending', async () => {
    const { fixture, element } = await render();
    http.expectOne('/v1/staff/invitations').flush([]);
    fixture.detectChanges();
    const input = element.querySelector<HTMLInputElement>('#team-email')!;
    input.value = 'not-an-email';
    input.dispatchEvent(new Event('input'));
    element.querySelector('form')?.dispatchEvent(new Event('submit'));
    fixture.detectChanges();

    expect(element.querySelector('#team-email-error')?.textContent).toContain('valid email');
    http.expectNone('/v1/staff/invitations');
  });

  it('sends an invite and adds the row with confirmation', async () => {
    const { fixture, element } = await render();
    http.expectOne('/v1/staff/invitations').flush([]);
    fixture.detectChanges();
    const input = element.querySelector<HTMLInputElement>('#team-email')!;
    input.value = 'new.admin@clinic.example';
    input.dispatchEvent(new Event('input'));
    const adminRadio = element.querySelector<HTMLInputElement>('input[value="admin"]')!;
    adminRadio.click();
    fixture.detectChanges();
    element.querySelector('form')?.dispatchEvent(new Event('submit'));
    const request = http.expectOne('/v1/staff/invitations');
    expect(request.request.body).toEqual({
      email: 'new.admin@clinic.example',
      role: 'admin',
    });
    const created = invitation({
      id: 'inv-3',
      email: 'new.admin@clinic.example',
      role: 'admin',
    });
    request.flush(created, { status: 201, statusText: 'Created' });
    fixture.detectChanges();

    expect(element.textContent).toContain(
      'Invitation sent to new.admin@clinic.example.',
    );
    expect(element.textContent).toContain('new.admin@clinic.example');
    expect(element.querySelector<HTMLInputElement>('#team-email')?.value).toBe('');
  });

  it('shows conflict copy when an invite email already has an account', async () => {
    const { fixture, element } = await render();
    http.expectOne('/v1/staff/invitations').flush([]);
    fixture.detectChanges();
    const input = element.querySelector<HTMLInputElement>('#team-email')!;
    input.value = 'taken@clinic.example';
    input.dispatchEvent(new Event('input'));
    element.querySelector('form')?.dispatchEvent(new Event('submit'));
    http.expectOne('/v1/staff/invitations').flush(
      { type: 'about:blank', title: 'taken', status: 409, code: 'email_taken' },
      { status: 409, statusText: 'Conflict' },
    );
    fixture.detectChanges();

    expect(element.querySelector('[role="alert"]')?.textContent).toContain(
      'An account with that email already exists.',
    );
  });

  it('revokes an invitation after confirmation and updates the list', async () => {
    const { fixture, element } = await render();
    http.expectOne('/v1/staff/invitations').flush([invitation()]);
    fixture.detectChanges();
    element.querySelector<HTMLButtonElement>('.team-revoke')!.click();
    fixture.detectChanges();
    expect(HTMLDialogElement.prototype.showModal).toHaveBeenCalled();
    const revoke = element.querySelector<HTMLButtonElement>('dialog .btn-danger')!;
    revoke.click();
    const request = http.expectOne('/v1/staff/invitations/inv-1');
    expect(request.request.method).toBe('DELETE');
    request.flush(null, { status: 204, statusText: 'No Content' });
    fixture.detectChanges();

    expect(element.querySelector('.team-row')).toBeNull();
    expect(element.textContent).toContain('Invitation for ana.lim@clinic.example revoked.');
    expect(element.textContent).toContain('No pending invitations');
  });

  it('formats expiry relative to now', () => {
    expect(invitationExpiry(new Date(now + 2 * 86_400_000).toISOString(), now)).toEqual({
      expired: false,
      label: 'Expires in 2 days',
    });
    expect(invitationExpiry(new Date(now - 2 * 86_400_000).toISOString(), now)).toEqual({
      expired: true,
      label: 'Expired 2 days ago',
    });
  });
});
