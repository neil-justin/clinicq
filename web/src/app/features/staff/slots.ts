import { ChangeDetectionStrategy, Component, ElementRef, OnInit, ViewChild, computed, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatDatepickerModule } from '@angular/material/datepicker';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { finalize } from 'rxjs';
import { ClinicApi, toApiError } from '../../core/api/clinic-api';
import { isServiceUnavailable } from '../../core/api/service-errors';
import type { DoctorResponse, SlotListItemResponse } from '../../core/api/generated/models';
import {
  addDays,
  clinicToday,
  formatClinicDate,
  formatClinicTime,
  formatDateOnly,
  toIsoDate,
} from '../../shared/patient-format';
import { ServiceUnavailableAlert } from '../../shared/service-unavailable-alert';

const SLOT_TIMES = Array.from({ length: 20 }, (_, index) => {
  const minutes = 8 * 60 + index * 30;
  return `${String(Math.floor(minutes / 60)).padStart(2, '0')}:${String(minutes % 60).padStart(2, '0')}`;
});

@Component({
  selector: 'app-staff-slots',
  imports: [
    ReactiveFormsModule,
    MatFormFieldModule,
    MatInputModule,
    MatDatepickerModule,
    MatSelectModule,
    ServiceUnavailableAlert,
  ],
  templateUrl: './slots.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Slots implements OnInit {
  private readonly fb = inject(FormBuilder);
  private readonly api = inject(ClinicApi);

  @ViewChild('removeDialog') removeDialog?: ElementRef<HTMLDialogElement>;

  readonly minDate = clinicToday();
  readonly maxDate = addDays(clinicToday(), 60);
  readonly times = SLOT_TIMES;
  readonly form = this.fb.nonNullable.group({
    doctorId: ['', [Validators.required]],
    date: [clinicToday(), [Validators.required]],
    time: ['09:00', [Validators.required]],
  });
  readonly doctors = signal<DoctorResponse[]>([]);
  readonly slots = signal<SlotListItemResponse[]>([]);
  readonly loading = signal(true);
  readonly saving = signal(false);
  readonly removingId = signal<string | null>(null);
  readonly removeTarget = signal<SlotListItemResponse | null>(null);
  readonly removeError = signal<string | null>(null);
  readonly busyAny = computed(() => this.saving() || this.removingId() !== null);
  readonly submitted = signal(false);
  readonly error = signal<string | null>(null);
  readonly unavailable = signal(false);
  readonly page = signal(1);
  readonly total = signal(0);
  readonly totalPages = signal(1);
  readonly pageSize = 10;
  readonly formatClinicDate = formatClinicDate;
  readonly formatClinicTime = formatClinicTime;
  readonly formatDateOnly = formatDateOnly;

  ngOnInit(): void {
    this.api.getDoctors().subscribe({
      next: (doctors) => this.doctors.set(doctors),
      error: () => this.doctors.set([]),
    });
    this.load();
  }

  load(): void {
    this.loading.set(true);
    this.error.set(null);
    this.unavailable.set(false);
    this.api
      .listStaffSlots({ page: this.page(), pageSize: this.pageSize })
      .pipe(finalize(() => this.loading.set(false)))
      .subscribe({
        next: (result) => {
          this.slots.set(result.items);
          this.total.set(Number(result.total));
          this.totalPages.set(Math.max(1, Math.ceil(Number(result.total) / Number(result.pageSize))));
        },
        error: (error: unknown) => {
          const apiError = toApiError(error);
          this.unavailable.set(isServiceUnavailable(error));
          this.error.set(
            this.unavailable()
              ? 'The service is still waking up. Try again.'
              : apiError.kind === 'network'
                ? 'Check your connection and try again.'
                : 'Could not load slots. Try again.',
          );
        },
      });
  }

  add(): void {
    this.submitted.set(true);
    this.form.markAllAsTouched();
    if (this.form.invalid || this.saving()) return;
    const { doctorId, date, time } = this.form.getRawValue();
    const startsAtUtc = new Date(`${toIsoDate(date)}T${time}:00+08:00`).toISOString();
    this.saving.set(true);
    this.error.set(null);
    this.api
      .createSlot(doctorId, startsAtUtc)
      .pipe(finalize(() => this.saving.set(false)))
      .subscribe({
        next: () => {
          this.submitted.set(false);
          this.form.patchValue({ time: '09:00' });
          this.page.set(1);
          this.load();
        },
        error: (error: unknown) => {
          const apiError = toApiError(error);
          this.error.set(
            apiError.code === 'doctor_not_found'
              ? 'That doctor no longer exists.'
              : 'Could not add the slot. Try again.',
          );
        },
      });
  }

  openRemove(slot: SlotListItemResponse): void {
    if (this.busyAny()) return;
    this.removeTarget.set(slot);
    this.removeError.set(null);
    this.removeDialog?.nativeElement.showModal();
  }

  cancelRemove(): void {
    if (this.removingId()) return;
    this.removeDialog?.nativeElement.close();
  }

  onRemoveDialogClose(): void {
    this.removeTarget.set(null);
    this.removeError.set(null);
  }

  preventCloseWhileBusy(event: Event): void {
    if (this.removingId()) event.preventDefault();
  }

  confirmRemove(): void {
    const slot = this.removeTarget();
    if (!slot || this.busyAny()) return;
    this.removingId.set(slot.id);
    this.removeError.set(null);
    this.api
      .deleteSlot(slot.id)
      .pipe(finalize(() => this.removingId.set(null)))
      .subscribe({
        next: () => {
          this.removeDialog?.nativeElement.close();
          this.removeTarget.set(null);
          if (this.slots().length === 1 && this.page() > 1) {
            this.page.update((page) => page - 1);
          }
          this.load();
        },
        error: (error: unknown) => {
          const apiError = toApiError(error);
          this.removeError.set(
            apiError.code === 'slot_booked'
              ? 'Booked slots cannot be removed.'
              : 'Could not remove the slot. Try again.',
          );
        },
      });
  }

  go(page: number): void {
    this.page.set(page);
    this.load();
  }
}
