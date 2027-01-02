import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatSelectModule } from '@angular/material/select';
import { RouterLink } from '@angular/router';
import { forkJoin } from 'rxjs';
import { finalize } from 'rxjs';
import { ApiError, ClinicApi } from '../../core/api/clinic-api';
import { isServiceUnavailable } from '../../core/api/service-errors';
import type { DoctorResponse, WaitlistResponse } from '../../core/api/generated/models';
import { formatClinicDate } from '../../shared/patient-format';
import { ServiceUnavailableAlert } from '../../shared/service-unavailable-alert';
import { createSkeletonLoading } from '../../shared/skeleton-loading';

interface WaitlistView extends WaitlistResponse {
  doctorName: string;
  position: number;
}

@Component({
  selector: 'app-waitlist',
  imports: [FormsModule, MatFormFieldModule, MatSelectModule, RouterLink, ServiceUnavailableAlert],
  templateUrl: './waitlist.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Waitlist implements OnInit {
  private readonly api = inject(ClinicApi);

  readonly entries = signal<WaitlistView[]>([]);
  readonly doctors = signal<DoctorResponse[]>([]);
  readonly availableDoctors = computed(() => {
    const joined = new Set(this.entries().map((entry) => entry.doctorId));
    return this.doctors().filter((doctor) => !joined.has(doctor.id));
  });
  readonly selectedDoctor = signal('');
  private readonly skeleton = createSkeletonLoading(() => this.entries().length === 0);
  readonly loading = this.skeleton.loading;
  readonly skeletonVisible = this.skeleton.visible;
  readonly error = signal<string | null>(null);
  readonly unavailable = signal(false);
  readonly joining = signal(false);
  readonly joinError = signal<string | null>(null);
  readonly joined = signal(false);
  private patientId = '';

  readonly formatClinicDate = formatClinicDate;

  ngOnInit(): void {
    this.load();
  }

  load(): void {
    this.skeleton.start();
    this.error.set(null);
    this.unavailable.set(false);
    forkJoin({
      profile: this.api.getMyProfile(),
      waitlist: this.api.listWaitlist({ pageSize: 100 }),
      doctors: this.api.getDoctors(),
    })
      .pipe(finalize(() => this.skeleton.stop()))
      .subscribe({
        next: ({ profile, waitlist, doctors }) => {
          this.patientId = profile.id;
          this.doctors.set(doctors);
          const names = new Map(doctors.map((doctor) => [doctor.id, doctor.fullName]));
          const oldestFirst = [...waitlist.items].sort(
            (a, b) => new Date(a.createdAtUtc).getTime() - new Date(b.createdAtUtc).getTime(),
          );
          this.entries.set(
            oldestFirst.map((entry, index) => ({
              ...entry,
              doctorName: names.get(entry.doctorId) ?? 'Clinic doctor',
              position: index + 1,
            })),
          );
          if (!this.availableDoctors().some((doctor) => doctor.id === this.selectedDoctor())) {
            this.selectedDoctor.set('');
          }
        },
        error: (error: unknown) => {
          this.entries.set([]);
          this.unavailable.set(isServiceUnavailable(error));
          this.error.set(this.messageFor(error as ApiError));
        },
      });
  }

  join(): void {
    if (!this.patientId || !this.selectedDoctor() || this.joining()) return;
    this.joining.set(true);
    this.joinError.set(null);
    this.joined.set(false);
    this.api
      .joinWaitlist(this.patientId, this.selectedDoctor())
      .pipe(finalize(() => this.joining.set(false)))
      .subscribe({
        next: () => {
          this.joined.set(true);
          this.selectedDoctor.set('');
          this.load();
        },
        error: (error: unknown) => {
          const apiError = error as ApiError;
          if (apiError?.code === 'already_on_waitlist') {
            this.joinError.set("You're already on that doctor's waitlist.");
            this.load();
            return;
          }
          if (apiError?.code === 'doctor_not_found') {
            this.joinError.set('That doctor is no longer available. Reload and choose again.');
            return;
          }
          if (apiError?.code === 'patient_not_found') {
            this.joinError.set('Your profile could not be found. Sign in again.');
            return;
          }
          this.joinError.set(
            apiError?.kind === 'network'
              ? 'Could not reach the clinic. Check your connection and try again.'
              : 'You could not be added to the waitlist. Try again.',
          );
        },
      });
  }

  private messageFor(error: ApiError): string {
    if (error?.kind === 'network') return 'Check your connection and try again.';
    return 'Your waitlist requests did not load. Try again in a moment.';
  }
}
