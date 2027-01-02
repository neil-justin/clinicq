import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { Observable, catchError, finalize, firstValueFrom, of, tap, throwError } from 'rxjs';

import { toApiError } from '../api/clinic-api';

export interface SessionInfo {
  authenticated: true;
  role: string;
  expiresAtUtc: string;
  refreshTokenExpiresAtUtc: string;
  csrfToken: string;
}

export interface LoginCredentials {
  email: string;
  password: string;
}

/** Keep the browser session in memory; tokens never reach browser storage. */
@Injectable({ providedIn: 'root' })
export class AuthSession {
  private readonly http = inject(HttpClient);
  private readonly sessionSignal = signal<SessionInfo | null>(null);
  private loaded = false;
  private loading: Promise<void> | null = null;

  readonly session = this.sessionSignal.asReadonly();
  readonly authenticated = computed(() => this.sessionSignal() !== null);
  readonly role = computed(() => this.sessionSignal()?.role ?? null);
  readonly isPatient = computed(() => this.role() === 'patient');
  readonly isStaff = computed(() => this.role() === 'staff' || this.role() === 'admin');
  readonly isAdmin = computed(() => this.role() === 'admin');
  readonly csrfToken = computed(() => this.sessionSignal()?.csrfToken ?? null);

  /** Restore the cookie session once; later calls reuse the loaded state. */
  ensureLoaded(): Promise<void> {
    if (this.loaded) return Promise.resolve();
    if (!this.loading) this.loading = this.load();
    return this.loading;
  }

  login(credentials: LoginCredentials): Observable<SessionInfo> {
    return this.http.post<SessionInfo>('/bff/auth/login', credentials).pipe(
      tap((session) => this.setSession(session)),
      catchError((error: unknown) => throwError(() => this.normalize(error))),
    );
  }

  googleSignIn(idToken: string): Observable<SessionInfo> {
    return this.http.post<SessionInfo>('/bff/auth/google', { idToken }).pipe(
      tap((session) => this.setSession(session)),
      catchError((error: unknown) => throwError(() => this.normalize(error))),
    );
  }

  refresh(): Observable<SessionInfo> {
    return this.http.post<SessionInfo>('/bff/auth/refresh', null).pipe(
      tap((session) => this.setSession(session)),
      catchError((error: unknown) => {
        if (error instanceof HttpErrorResponse && error.status === 401) this.clear();
        return throwError(() => toApiError(error));
      }),
    );
  }

  logout(): Observable<void> {
    return this.http.post<void>('/bff/auth/logout', null).pipe(
      catchError(() => of(undefined)),
      finalize(() => this.clear()),
    );
  }

  clear(): void {
    this.sessionSignal.set(null);
    this.loaded = true;
    this.loading = null;
  }

  private async load(): Promise<void> {
    try {
      const session = await firstValueFrom(this.http.get<SessionInfo>('/bff/session'));
      this.sessionSignal.set(session);
    } catch (error) {
      this.sessionSignal.set(null);
      if (!(error instanceof HttpErrorResponse) || error.status !== 401) {
        // Network or hosting errors leave the visitor anonymous; guards redirect to login.
      }
    } finally {
      this.loaded = true;
      this.loading = null;
    }
  }

  private setSession(session: SessionInfo): void {
    this.sessionSignal.set(session);
    this.loaded = true;
    this.loading = null;
  }

  private normalize(error: unknown) {
    return toApiError(error);
  }
}
