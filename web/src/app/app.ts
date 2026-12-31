import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { AuthSession } from './core/auth/auth-session';

@Component({
  selector: 'app-root',
  imports: [RouterLink, RouterLinkActive, RouterOutlet],
  templateUrl: './app.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class App {
  readonly session = inject(AuthSession);
  readonly menuOpen = signal(false);
  private readonly router = inject(Router);

  constructor() {
    void this.session.ensureLoaded();
  }

  logout(): void {
    this.session.logout().subscribe({
      next: () => void this.router.navigateByUrl('/login'),
    });
  }
}
