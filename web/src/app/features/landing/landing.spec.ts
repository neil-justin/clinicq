import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { AuthSession } from '../../core/auth/auth-session';
import { Landing } from './landing';

type Role = 'patient' | 'staff' | null;

async function renderLanding(role: Role) {
  TestBed.resetTestingModule();
  await TestBed.configureTestingModule({
    imports: [Landing],
    providers: [
      provideRouter([]),
      {
        provide: AuthSession,
        useValue: {
          authenticated: () => role !== null,
          isStaff: () => role === 'staff',
        },
      },
    ],
  }).compileComponents();

  const fixture = TestBed.createComponent(Landing);
  fixture.detectChanges();
  return fixture.nativeElement as HTMLElement;
}

describe('Landing page', () => {
  it('renders the landing sections and main routes for guests', async () => {
    const element = await renderLanding(null);

    expect(element.querySelector('h1')?.textContent?.replace(/\s+/g, ' ').trim()).toBe(
      'Clinic appointment booking.',
    );
    expect(element.querySelectorAll('main section')).toHaveLength(3);
    for (const id of ['product', 'why', 'stack']) {
      expect(element.querySelector(`#${id}`)).not.toBeNull();
    }
    expect(element.querySelector('a[href="/find-care"]')).not.toBeNull();
    expect(element.querySelector('a[href="/login"]')).not.toBeNull();
    expect(
      element.querySelector('a[href="https://github.com/neil-justin/clinicq"]'),
    ).not.toBeNull();

    const logos = Array.from(element.querySelectorAll('.landing-tech img'));
    expect(logos).toHaveLength(7);
    for (const logo of logos) {
      expect(logo.getAttribute('src')).toMatch(/^\/images\/landing\/tech\//);
    }
    expect(element.querySelector('.landing-footer__bottom p')?.textContent?.trim()).toBe(
      `© ${new Date().getFullYear()} Clinicq`,
    );
  });

  it('replaces guest actions with Open Clinicq for signed-in patients', async () => {
    const element = await renderLanding('patient');
    const header = element.querySelector('.landing-header') as HTMLElement;
    const footer = element.querySelector('.landing-footer') as HTMLElement;

    const headerLinks = Array.from(header.querySelectorAll('a[href="/find-care"]')).map((link) =>
      link.textContent?.trim(),
    );
    const footerLinks = Array.from(footer.querySelectorAll('a[href="/find-care"]')).map((link) =>
      link.textContent?.trim(),
    );
    expect(header.querySelector('a[href="/login"]')).toBeNull();
    expect(headerLinks).toEqual(['Open Clinicq']);
    expect(footer.querySelector('a[href="/login"]')).toBeNull();
    expect(footerLinks).toContain('Open Clinicq');
  });

  it('shows Staff console instead of guest actions for signed-in staff', async () => {
    const element = await renderLanding('staff');
    const header = element.querySelector('.landing-header') as HTMLElement;
    const footer = element.querySelector('.landing-footer') as HTMLElement;

    expect(header.querySelector('a[href="/login"]')).toBeNull();
    expect(header.querySelector('a[href="/staff/schedule"]')?.textContent?.trim()).toBe(
      'Staff console',
    );
    expect(header.querySelector('a[href="/find-care"]')).toBeNull();
    expect(footer.querySelector('a[href="/login"]')).toBeNull();
    expect(footer.querySelector('a[href="/staff/schedule"]')?.textContent?.trim()).toBe(
      'Staff console',
    );
  });
});
