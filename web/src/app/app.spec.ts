import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Title } from '@angular/platform-browser';
import { Router, provideRouter, withComponentInputBinding } from '@angular/router';
import { App } from './app';
import { routes } from './app.routes';

describe('App shell', () => {
  let fixture: ComponentFixture<App>;
  let router: Router;
  let title: Title;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [App],
      providers: [provideRouter(routes, withComponentInputBinding())],
    }).compileComponents();

    fixture = TestBed.createComponent(App);
    router = TestBed.inject(Router);
    title = TestBed.inject(Title);
    fixture.detectChanges();
    await fixture.whenStable();
  });

  it('renders the bare landmarks and skip link', () => {
    const element = fixture.nativeElement as HTMLElement;

    expect(element.querySelector('a[href="#main-content"]')?.textContent?.trim()).toBe(
      'Skip to main content',
    );
    expect(element.querySelector('header a')?.textContent?.trim()).toBe('Clinicq');
    expect(element.querySelector('main#main-content')).not.toBeNull();
    expect(element.querySelector('header nav')).toBeNull();
  });

  it('renders every route in the route map with its placeholder path', async () => {
    const cases: ReadonlyArray<readonly [string, string, string]> = [
      ['/', '/', 'public'],
      ['/login', '/login', 'public'],
      ['/signup', '/signup', 'public'],
      ['/verify-email', '/verify-email', 'public'],
      ['/forgot-password', '/forgot-password', 'public'],
      ['/reset-password', '/reset-password', 'public'],
      ['/legal/privacy', '/legal/privacy', 'legal'],
      ['/legal/terms', '/legal/terms', 'legal'],
      ['/book', '/book', 'patient'],
      ['/book/confirmation', '/book/confirmation', 'patient'],
      ['/waitlist', '/waitlist', 'patient'],
      ['/appointments', '/appointments', 'patient'],
      ['/account', '/account', 'patient'],
      ['/chat', '/chat', 'patient'],
      ['/checkout/return', '/checkout/return', 'patient'],
      ['/staff/schedule', '/staff/schedule', 'staff'],
      ['/staff/slots', '/staff/slots', 'staff'],
      ['/staff/bookings', '/staff/bookings', 'staff'],
      ['/staff/waitlist', '/staff/waitlist', 'staff'],
      ['/staff/payments', '/staff/payments', 'staff'],
      ['/staff/operations', '/staff/operations', 'staff'],
      ['/error', '/error', 'error'],
      ['/forbidden', '/forbidden', 'error'],
      ['/not-found', '/not-found', 'error'],
      ['/this-page-does-not-exist', '**', 'error'],
    ];

    for (const [url, path, section] of cases) {
      await router.navigateByUrl(url);
      fixture.detectChanges();
      await fixture.whenStable();

      const element = fixture.nativeElement as HTMLElement;
      expect(element.querySelector('h1')?.textContent?.trim()).toBe(path);
      expect(element.querySelector('article p')?.textContent?.trim()).toBe(section);
      expect(title.getTitle()).toBe(`${path} — Clinicq`);
    }
  });

  it('redirects the staff and legal roots to their first page', async () => {
    await router.navigateByUrl('/staff');
    fixture.detectChanges();
    await fixture.whenStable();
    expect(router.url).toBe('/staff/schedule');

    await router.navigateByUrl('/legal');
    fixture.detectChanges();
    await fixture.whenStable();
    expect(router.url).toBe('/legal/privacy');
  });
});
