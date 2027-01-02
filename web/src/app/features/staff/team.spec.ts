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

function account(overrides: Record<string, unknown> = {}) {
  return {
    id: 'acct-1',
    email: 'admin@clinic.example',
    role: 'admin',
    deactivatedAtUtc: null,
    isCurrentUser: false,
    ...overrides,
  };
}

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

function page<T>(items: T[], total = items.length, pageNumber = 1, pageSize = 10) {
  return { items, page: pageNumber, pageSize, total };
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

  function expectAccounts(pageNumber = 1) {
    const request = http.expectOne(
      (req) =>
        req.url === '/v1/staff/accounts' &&
        req.params.get('page') === String(pageNumber) &&
        req.params.get('pageSize') === '10',
    );
    return request;
  }

  function expectInvitations(pageNumber = 1) {
    const request = http.expectOne(
      (req) =>
        req.url === '/v1/staff/invitations' &&
        req.params.get('page') === String(pageNumber) &&
        req.params.get('pageSize') === '10',
    );
    return request;
  }

  function flushLists(
    accounts: ReturnType<typeof account>[] = [],
    invitations: ReturnType<typeof invitation>[] = [],
    accountsTotal = accounts.length,
    invitationsTotal = invitations.length,
  ) {
    expectAccounts().flush(page(accounts, accountsTotal));
    expectInvitations().flush(page(invitations, invitationsTotal));
  }

  async function openMenu(element: HTMLElement, email: string) {
    const trigger = element.querySelector<HTMLButtonElement>(
      `[aria-label="Actions for ${email}"]`,
    )!;
    trigger.click();
    await Promise.resolve();
    return [...document.querySelectorAll<HTMLButtonElement>('.mat-mdc-menu-item')];
  }

  it('renders paginated members with role and deactivated status', async () => {
    const { fixture, element } = await render();
    flushLists(
      [
        account(),
        account({ id: 'acct-2', email: 'joy.cruz@clinic.example', role: 'staff', deactivatedAtUtc: past }),
      ],
      [invitation()],
    );
    fixture.detectChanges();

    expect(element.textContent).toContain('admin@clinic.example');
    expect(element.textContent).toContain('Deactivated');
    expect(element.querySelector('.team-account-row--off')?.textContent).toContain('joy.cruz@clinic.example');
    expect(element.querySelector('#team-tab-members')?.getAttribute('aria-selected')).toBe('true');
    expect(element.textContent).toContain('Page 1 of 1 · 2 total');

    element.querySelector<HTMLButtonElement>('#team-tab-invitations')!.click();
    fixture.detectChanges();
    expect(element.textContent).toContain('ana.lim@clinic.example');
    expect(element.textContent).toContain('Page 1 of 1 · 1 total');
  });

  it('loads the next page of members', async () => {
    const { fixture, element } = await render();
    expectAccounts(1).flush(
      page([account()], 12),
    );
    expectInvitations(1).flush(page([], 0));
    fixture.detectChanges();

    const next = [...element.querySelectorAll<HTMLButtonElement>('.team-pager button')].find(
      (button) => button.textContent?.trim() === 'Next',
    )!;
    expect(next.disabled).toBe(false);
    next.click();
    fixture.detectChanges();
    expectAccounts(2).flush(
      page([account({ id: 'acct-12', email: 'zoe@clinic.example', role: 'staff' })], 12, 2),
    );
    fixture.detectChanges();

    expect(element.textContent).toContain('zoe@clinic.example');
    expect(element.textContent).toContain('Page 2 of 2 · 12 total');
  });

  it('shows the empty state when there are no pending invitations', async () => {
    const { fixture, element } = await render();
    flushLists([account()], []);
    fixture.detectChanges();

    element.querySelector<HTMLButtonElement>('#team-tab-invitations')!.click();
    fixture.detectChanges();

    expect(element.textContent).toContain('No pending invitations');
    expect(element.querySelector('.team-invite-row')).toBeNull();
  });

  it('validates the invite form before sending', async () => {
    const { fixture, element } = await render();
    flushLists([account()], []);
    fixture.detectChanges();
    element.querySelector<HTMLButtonElement>('#team-tab-invitations')!.click();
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
    flushLists([account()], []);
    fixture.detectChanges();
    element.querySelector<HTMLButtonElement>('#team-tab-invitations')!.click();
    fixture.detectChanges();
    const input = element.querySelector<HTMLInputElement>('#team-email')!;
    input.value = 'new.admin@clinic.example';
    input.dispatchEvent(new Event('input'));
    const adminRadio = element.querySelector<HTMLInputElement>('input[value="admin"]')!;
    adminRadio.click();
    fixture.detectChanges();
    element.querySelector('form')?.dispatchEvent(new Event('submit'));
    const request = http.expectOne(
      (req) => req.url === '/v1/staff/invitations' && req.method === 'POST',
    );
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

    expect(element.textContent).toContain('Invitation sent to new.admin@clinic.example.');
    expect(element.textContent).toContain('new.admin@clinic.example');
    expect(element.querySelector<HTMLInputElement>('#team-email')?.value).toBe('');
    expect(element.textContent).toContain('Page 1 of 1 · 1 total');
  });

  it('shows conflict copy when an invite email already has an account', async () => {
    const { fixture, element } = await render();
    flushLists([account()], []);
    fixture.detectChanges();
    element.querySelector<HTMLButtonElement>('#team-tab-invitations')!.click();
    fixture.detectChanges();
    const input = element.querySelector<HTMLInputElement>('#team-email')!;
    input.value = 'taken@clinic.example';
    input.dispatchEvent(new Event('input'));
    element.querySelector('form')?.dispatchEvent(new Event('submit'));
    http
      .expectOne((req) => req.url === '/v1/staff/invitations' && req.method === 'POST')
      .flush(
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
    flushLists([account()], [invitation()]);
    fixture.detectChanges();
    element.querySelector<HTMLButtonElement>('#team-tab-invitations')!.click();
    fixture.detectChanges();
    element.querySelector<HTMLButtonElement>('.team-revoke')!.click();
    fixture.detectChanges();
    expect(HTMLDialogElement.prototype.showModal).toHaveBeenCalled();
    const revoke = element.querySelector<HTMLButtonElement>('.team-revoke-dialog .btn-danger')!;
    revoke.click();
    const request = http.expectOne('/v1/staff/invitations/inv-1');
    expect(request.request.method).toBe('DELETE');
    request.flush(null, { status: 204, statusText: 'No Content' });
    fixture.detectChanges();
    expectInvitations(1).flush(page([], 0));
    fixture.detectChanges();

    expect(element.querySelector('.team-invite-row')).toBeNull();
    expect(element.textContent).toContain('Invitation for ana.lim@clinic.example revoked.');
    expect(element.textContent).toContain('No pending invitations');
  });

  it('changes a member role after confirmation and disables other actions while busy', async () => {
    const { fixture, element } = await render();
    flushLists([
      account(),
      account({ id: 'acct-2', email: 'ana.lim@clinic.example', role: 'staff' }),
    ]);
    fixture.detectChanges();

    const menuItems = await openMenu(element, 'ana.lim@clinic.example');
    menuItems.find((item) => item.textContent?.trim() === 'Make admin')!.click();
    fixture.detectChanges();
    expect(HTMLDialogElement.prototype.showModal).toHaveBeenCalled();
    const confirm = [...element.querySelectorAll<HTMLButtonElement>('dialog[open] button, dialog .btn-primary')].find(
      (button) => button.textContent?.includes('Make admin'),
    )!;
    confirm.click();
    fixture.detectChanges();

    const trigers = [...element.querySelectorAll<HTMLButtonElement>('.team-kebab')];
    expect(trigers.every((button) => button.disabled)).toBe(true);
    const patch = http.expectOne((req) => req.url === '/v1/staff/accounts/acct-2' && req.method === 'PATCH');
    expect(patch.request.body).toEqual({ role: 'admin', active: null });
    patch.flush(account({ id: 'acct-2', email: 'ana.lim@clinic.example', role: 'admin' }));
    fixture.detectChanges();

    expect(element.textContent).toContain('ana.lim@clinic.example is now admin.');
    expect(element.textContent).toContain('Admin');
    expect(trigers.some((button) => button.disabled)).toBe(false);
  });

  it('shows the last-admin error in the confirmation dialog', async () => {
    const { fixture, element } = await render();
    flushLists([account()]);
    fixture.detectChanges();

    const menuItems = await openMenu(element, 'admin@clinic.example');
    menuItems.find((item) => item.textContent?.trim() === 'Deactivate account')!.click();
    fixture.detectChanges();
    const confirm = element.querySelector<HTMLButtonElement>('.team-revoke-dialog .btn-danger')!;
    confirm.click();
    const patch = http.expectOne((req) => req.url === '/v1/staff/accounts/acct-1' && req.method === 'PATCH');
    expect(patch.request.body).toEqual({ role: null, active: false });
    patch.flush(
      { type: 'about:blank', title: 'last admin', status: 409, code: 'last_admin' },
      { status: 409, statusText: 'Conflict' },
    );
    fixture.detectChanges();

    expect(element.querySelector('.team-revoke-dialog .form-error')?.textContent).toContain(
      'At least one active admin account is required.',
    );
  });

  it('loads the next page of invitations', async () => {
    const { fixture, element } = await render();
    expectAccounts().flush(page([account()]));
    expectInvitations().flush(page([invitation()], 12));
    fixture.detectChanges();
    element.querySelector<HTMLButtonElement>('#team-tab-invitations')!.click();
    fixture.detectChanges();
    const next = [...element.querySelectorAll<HTMLButtonElement>('#team-panel-invitations .team-pager button')].find(
      (button) => button.textContent?.trim() === 'Next',
    )!;
    next.click();
    fixture.detectChanges();
    expectInvitations(2).flush(
      page([invitation({ id: 'inv-12', email: 'zoe@clinic.example' })], 12, 2),
    );
    fixture.detectChanges();

    expect(element.textContent).toContain('zoe@clinic.example');
    expect(element.textContent).toContain('Page 2 of 2 · 12 total');
  });

  it('reloads members after deactivation so deactivated rows move last', async () => {
    const { fixture, element } = await render();
    flushLists([
      account({ id: 'z-acct', email: 'zoe@clinic.example', role: 'staff' }),
      account(),
    ]);
    fixture.detectChanges();
    const menuItems = await openMenu(element, 'zoe@clinic.example');
    menuItems.find((item) => item.textContent?.trim() === 'Deactivate account')!.click();
    fixture.detectChanges();
    element.querySelector<HTMLButtonElement>('.team-revoke-dialog .btn-danger')!.click();
    http
      .expectOne((req) => req.url === '/v1/staff/accounts/z-acct' && req.method === 'PATCH')
      .flush(account({ id: 'z-acct', email: 'zoe@clinic.example', role: 'staff', deactivatedAtUtc: past }));
    fixture.detectChanges();
    expectAccounts(1).flush(
      page([
        account(),
        account({ id: 'z-acct', email: 'zoe@clinic.example', role: 'staff', deactivatedAtUtc: past }),
      ]),
    );
    fixture.detectChanges();

    const rows = [...element.querySelectorAll('.team-account-row')];
    expect(rows.at(-1)?.textContent).toContain('zoe@clinic.example');
    expect(element.textContent).toContain('zoe@clinic.example deactivated.');
  });

  it('marks the current admin row and limits self actions to sign out sessions', async () => {
    const { fixture, element } = await render();
    flushLists([account({ isCurrentUser: true })]);
    fixture.detectChanges();

    expect(element.textContent).toContain('You');
    const menuItems = await openMenu(element, 'admin@clinic.example');
    expect(menuItems.map((item) => item.textContent?.trim())).toEqual(['Sign out sessions']);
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
