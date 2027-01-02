import { ChangeDetectionStrategy, Component, ElementRef, HostListener, computed, effect, inject, signal, viewChild } from '@angular/core';
import { NavigationEnd, Router, RouterLink, RouterOutlet } from '@angular/router';
import { ClinicApi } from './core/api/clinic-api';
import { ServiceWakeStatus } from './core/api/service-wake-status';
import { AuthSession } from './core/auth/auth-session';

@Component({
  selector: 'app-root',
  imports: [RouterLink, RouterOutlet],
  templateUrl: './app.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class App {
  readonly session = inject(AuthSession);
  readonly wakeStatus = inject(ServiceWakeStatus);
  private readonly router = inject(Router);
  private readonly api = inject(ClinicApi);
  readonly menuOpen = signal(false);
  readonly profileOpen = signal(false);
  readonly currentPath = signal(this.router.url.split(/[?#]/, 1)[0] || '/');
  readonly showAppHeader = computed(() => this.currentPath() !== '/');
  readonly activeSection = computed(() => {
    const path = this.currentPath();
    if (path === '/find-care' || path.startsWith('/book')) return 'care';
    if (path.startsWith('/appointments') || path.startsWith('/checkout') || path.startsWith('/payments'))
      return 'appointments';
    if (path.startsWith('/waitlist')) return 'waitlist';
    if (path.startsWith('/chat')) return 'chat';
    if (path.startsWith('/account')) return 'account';
    if (path.startsWith('/staff/team')) return 'team';
    if (path.startsWith('/staff/slots')) return 'slots';
    if (path.startsWith('/staff/bookings')) return 'bookings';
    if (path.startsWith('/staff/waitlist')) return 'staff-waitlist';
    if (path.startsWith('/staff/payments')) return 'staff-payments';
    if (path.startsWith('/staff/operations')) return 'staff-operations';
    if (path.startsWith('/staff')) return 'schedule';
    return '';
  });
  readonly initials = signal('AC');
  private readonly menuToggle = viewChild<ElementRef<HTMLButtonElement>>('menuToggle');
  private readonly mobileMenu = viewChild<ElementRef<HTMLElement>>('mobileMenu');
  private loadedFor = '';

  constructor() {
    void this.session.ensureLoaded();
    this.router.events.subscribe((event) => {
      if (event instanceof NavigationEnd) {
        this.currentPath.set(event.urlAfterRedirects.split(/[?#]/, 1)[0] || '/');
      }
    });
    effect(() => {
      const current = this.session.session();
      if (current?.role !== 'patient' || this.loadedFor === current.expiresAtUtc) return;
      this.loadedFor = current.expiresAtUtc;
      this.api.getMyProfile().subscribe({
        next: (profile) => this.initials.set(initialsOf(profile.name)),
        error: () => this.initials.set('AC'),
      });
    });
    effect(() => {
      const open = this.menuOpen();
      if (typeof document === 'undefined') return;
      document.body.style.overflow = open ? 'hidden' : '';
      if (open) setTimeout(() => this.mobileMenu()?.nativeElement.querySelector<HTMLElement>('a, button')?.focus());
    });
  }

  @HostListener('document:keydown.escape')
  closeMenus(): void {
    const wasOpen = this.menuOpen();
    this.menuOpen.set(false);
    this.profileOpen.set(false);
    if (wasOpen) this.menuToggle()?.nativeElement.focus();
  }

  @HostListener('document:click')
  closeProfileMenu(): void {
    this.profileOpen.set(false);
  }

  toggleMenu(): void {
    const next = !this.menuOpen();
    this.menuOpen.set(next);
    if (!next) this.menuToggle()?.nativeElement.focus();
  }

  toggleProfile(event: Event): void {
    event.stopPropagation();
    this.profileOpen.update((open) => !open);
  }

  closeMenu(restoreFocus = false): void {
    this.menuOpen.set(false);
    if (restoreFocus) this.menuToggle()?.nativeElement.focus();
  }

  logout(): void {
    this.menuOpen.set(false);
    this.profileOpen.set(false);
    this.session.logout().subscribe({
      next: () => void this.router.navigateByUrl('/login'),
    });
  }
}

function initialsOf(name: string): string {
  const parts = name.trim().split(/\s+/).filter(Boolean);
  if (parts.length === 0) return 'AC';
  return (parts[0][0] + (parts.length > 1 ? parts[parts.length - 1][0] : '')).toUpperCase();
}
