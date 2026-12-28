import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';

interface NavLink {
  readonly path: string;
  readonly label: string;
}

@Component({
  selector: 'app-root',
  imports: [RouterLink, RouterLinkActive, RouterOutlet],
  templateUrl: './app.html',
  styleUrl: './app.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class App {
  protected readonly primaryLinks: readonly NavLink[] = [
    { path: '/', label: 'Home' },
    { path: '/book', label: 'Book' },
    { path: '/appointments', label: 'Appointments' },
    { path: '/waitlist', label: 'Waitlist' },
    { path: '/chat', label: 'Chat' },
    { path: '/account', label: 'Account' },
    { path: '/staff', label: 'Staff' },
    { path: '/login', label: 'Log in' },
    { path: '/signup', label: 'Sign up' },
  ];

  protected readonly legalLinks: readonly NavLink[] = [
    { path: '/legal/privacy', label: 'Privacy' },
    { path: '/legal/terms', label: 'Terms' },
  ];
}
