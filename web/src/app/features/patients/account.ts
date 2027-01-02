import { ChangeDetectionStrategy, Component, ElementRef, OnInit, ViewChild, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { finalize } from 'rxjs';
import { ApiError, ClinicApi } from '../../core/api/clinic-api';
import { isServiceUnavailable } from '../../core/api/service-errors';
import type { PatientResponse } from '../../core/api/generated/models';
import { AuthSession } from '../../core/auth/auth-session';
import { ServiceUnavailableAlert } from '../../shared/service-unavailable-alert';
import { createSkeletonLoading } from '../../shared/skeleton-loading';

@Component({
  selector: 'app-account',
  imports: [ServiceUnavailableAlert],
  templateUrl: './account.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Account implements OnInit {
  private readonly api = inject(ClinicApi);
  private readonly session = inject(AuthSession);
  private readonly router = inject(Router);

  @ViewChild('deleteDialog') deleteDialog?: ElementRef<HTMLDialogElement>;

  readonly profile = signal<PatientResponse | null>(null);
  private readonly skeleton = createSkeletonLoading(() => !this.profile());
  readonly loading = this.skeleton.loading;
  readonly skeletonVisible = this.skeleton.visible;
  readonly error = signal<string | null>(null);
  readonly unavailable = signal(false);
  readonly exporting = signal(false);
  readonly exportError = signal<string | null>(null);
  readonly exported = signal(false);
  readonly understand = signal(false);
  readonly deleting = signal(false);
  readonly deleteError = signal<string | null>(null);

  initials = 'AC';

  ngOnInit(): void {
    this.load();
  }

  load(): void {
    this.skeleton.start();
    this.error.set(null);
    this.unavailable.set(false);
    this.api
      .getMyProfile()
      .pipe(finalize(() => this.skeleton.stop()))
      .subscribe({
        next: (profile) => {
          this.profile.set(profile);
          this.initials = initialsOf(profile.name);
        },
        error: (error: unknown) => {
          this.unavailable.set(isServiceUnavailable(error));
          this.error.set(this.messageFor(error as ApiError));
        },
      });
  }

  exportData(): void {
    if (this.exporting()) return;
    this.exporting.set(true);
    this.exportError.set(null);
    this.exported.set(false);
    this.api
      .exportMyData()
      .pipe(finalize(() => this.exporting.set(false)))
      .subscribe({
        next: (blob) => {
          const url = URL.createObjectURL(blob);
          const link = document.createElement('a');
          link.href = url;
          link.download = 'clinicq-export.ndjson';
          link.click();
          URL.revokeObjectURL(url);
          this.exported.set(true);
        },
        error: (error: unknown) => {
          this.exportError.set(this.messageFor(error as ApiError, 'Your data could not be downloaded. Try again.'));
        },
      });
  }

  openDelete(): void {
    this.understand.set(false);
    this.deleteError.set(null);
    this.deleteDialog?.nativeElement.showModal();
  }

  closeDelete(): void {
    if (this.deleting()) return;
    this.deleteDialog?.nativeElement.close();
  }

  onDeleteClose(): void {
    this.deleteError.set(null);
    this.understand.set(false);
  }

  confirmDelete(): void {
    if (!this.understand() || this.deleting()) return;
    this.deleting.set(true);
    this.deleteError.set(null);
    this.api
      .deleteMyAccount()
      .pipe(finalize(() => this.deleting.set(false)))
      .subscribe({
        next: () => {
          this.deleteDialog?.nativeElement.close();
          this.session.clear();
          void this.router.navigateByUrl('/login');
        },
        error: (error: unknown) => {
          this.deleteError.set(
            this.messageFor(error as ApiError, 'Your account could not be deleted. Try again.'),
          );
        },
      });
  }

  private messageFor(error: ApiError, fallback = 'Your account details did not load. Try again in a moment.'): string {
    if (error?.kind === 'network') return 'Check your connection and try again.';
    if (error?.code === 'patient_not_found') return 'Your profile could not be found. Sign in again.';
    return fallback;
  }
}

function initialsOf(name: string): string {
  const parts = name.trim().split(/\s+/).filter(Boolean);
  if (parts.length === 0) return 'AC';
  return (parts[0][0] + (parts.length > 1 ? parts[parts.length - 1][0] : '')).toUpperCase();
}
