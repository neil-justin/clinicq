import { ChangeDetectionStrategy, Component, ElementRef, OnInit, ViewChild, computed, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatDatepickerModule } from '@angular/material/datepicker';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { catchError, finalize, forkJoin, of } from 'rxjs';
import { ApiError, ClinicApi } from '../../core/api/clinic-api';
import { isServiceUnavailable } from '../../core/api/service-errors';
import type {
  DoctorResponse,
  PagedResponseOfBookingListItemResponse,
} from '../../core/api/generated/models';
import {
  CLINIC_TIME_ZONE,
  addDays,
  clinicToday,
  formatDateOnly,
  formatClinicTime,
  fromIsoDate,
  maxBookingDate,
  minBookingDate,
  toIsoDate,
} from '../../shared/patient-format';
import { ServiceUnavailableAlert } from '../../shared/service-unavailable-alert';
import { createSkeletonLoading } from '../../shared/skeleton-loading';

interface SlotView {
  id: string;
  doctorId: string;
  doctorName: string;
  doctorSpecialty: string | null;
  doctorPhotoUrl: string | null;
  initials: string;
  startsAtUtc: string;
  time: string;
  hour: number;
  conflict: boolean;
}

interface SlotGroup {
  label: string;
  slots: SlotView[];
}

@Component({
  selector: 'app-discovery',
  imports: [
    ReactiveFormsModule,
    RouterLink,
    MatFormFieldModule,
    MatInputModule,
    MatDatepickerModule,
    MatSelectModule,
    ServiceUnavailableAlert,
  ],
  templateUrl: './discovery.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Discovery implements OnInit {
  private readonly fb = inject(FormBuilder);
  private readonly api = inject(ClinicApi);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);

  @ViewChild('dateInput') dateInput?: ElementRef<HTMLInputElement>;

  readonly minDate = minBookingDate();
  readonly maxDate = maxBookingDate();
  readonly windowDays = Math.round((this.maxDate.getTime() - this.minDate.getTime()) / 86400000);
  readonly form = this.fb.nonNullable.group({
    date: [addDays(clinicToday(), 1), [Validators.required]],
    doctorId: [''],
  });
  readonly doctors = signal<DoctorResponse[]>([]);
  readonly slots = signal<SlotView[]>([]);
  private readonly skeleton = createSkeletonLoading(() => this.slots().length === 0);
  readonly loading = this.skeleton.loading;
  readonly skeletonVisible = this.skeleton.visible;
  readonly searched = signal(false);
  readonly searchedDate = signal<Date | null>(null);
  readonly error = signal<string | null>(null);
  readonly unavailable = signal(false);
  readonly total = signal(0);
  readonly page = signal(1);
  readonly pageSize = 10;
  readonly totalPages = computed(() => Math.max(1, Math.ceil(this.total() / this.pageSize)));
  readonly slotGroups = computed<SlotGroup[]>(() => {
    const groups: SlotGroup[] = [];
    for (const slot of this.slots()) {
      const label = slot.hour < 12 ? 'Morning' : 'Afternoon';
      const last = groups[groups.length - 1];
      if (last && last.label === label) last.slots.push(slot);
      else groups.push({ label, slots: [slot] });
    }
    return groups;
  });
  readonly existingStarts = signal<Set<number>>(new Set());
  readonly formatDateOnly = formatDateOnly;
  readonly formatShortDate = (date: Date) =>
    new Intl.DateTimeFormat('en-US', { weekday: 'short', month: 'short', day: 'numeric' }).format(date);

  ngOnInit(): void {
    const params = this.route.snapshot.queryParamMap;
    const requestedDate = params.get('date');
    const initialDate = requestedDate ? fromIsoDate(requestedDate) : null;
    if (initialDate && initialDate >= this.minDate && initialDate <= this.maxDate) {
      this.form.controls.date.setValue(initialDate);
    }
    const doctorId = params.get('doctor');
    if (doctorId) this.form.controls.doctorId.setValue(doctorId);

    const emptyBookings: PagedResponseOfBookingListItemResponse = {
      items: [],
      page: 1,
      pageSize: 100,
      total: 0,
    };
    forkJoin({
      doctors: this.api.getDoctors().pipe(catchError(() => of([] as DoctorResponse[]))),
      bookings: this.api.listBookings({ pageSize: 100 }).pipe(catchError(() => of(emptyBookings))),
    }).subscribe(({ doctors, bookings }) => {
      this.doctors.set(doctors);
      this.existingStarts.set(
        new Set(bookings.items.map((booking) => new Date(booking.slotStartsAtUtc).getTime())),
      );
      if (doctorId && !doctors.some((doctor) => doctor.id === doctorId)) {
        this.form.controls.doctorId.setValue('');
      }
      this.search(false);
    });
  }

  openSlot(slot: SlotView, event: MouseEvent): void {
    if (slot.conflict || (event.target as HTMLElement).closest('a')) return;
    void this.router.navigate(['/book'], {
      queryParams: {
        slotId: slot.id,
        doctorId: slot.doctorId,
        doctor: slot.doctorName,
        start: slot.startsAtUtc,
      },
    });
  }

  clearFilters(): void {
    if (this.loading()) return;
    this.form.setValue({ date: addDays(clinicToday(), 1), doctorId: '' });
    this.form.markAsUntouched();
    this.page.set(1);
    void this.router.navigate([], { queryParams: {}, replaceUrl: true });
    this.search(false);
  }

  submit(): void {
    this.form.markAllAsTouched();
    if (this.form.invalid || this.loading()) return;
    this.page.set(1);
    this.search(true);
  }

  focusDate(): void {
    this.dateInput?.nativeElement.focus();
  }

  retry(): void {
    this.search(false);
  }

  goToPage(page: number): void {
    if (page < 1 || page > this.totalPages() || page === this.page() || this.loading()) return;
    this.page.set(page);
    this.search(false);
  }

  private search(updateUrl: boolean): void {
    const { date, doctorId } = this.form.getRawValue();
    if (!date) return;
    const iso = toIsoDate(date);
    if (date < this.minDate || date > this.maxDate) return;
    if (updateUrl) {
      void this.router.navigate([], {
        queryParams: { date: iso, doctor: doctorId || null },
        queryParamsHandling: 'merge',
        replaceUrl: true,
      });
    }
    this.skeleton.start();
    this.error.set(null);
    this.unavailable.set(false);
    this.api
      .searchSlots({ date: iso, ...(doctorId ? { doctorId } : {}), page: this.page(), pageSize: this.pageSize })
      .pipe(finalize(() => this.skeleton.stop()))
      .subscribe({
        next: (result) => {
          const doctorById = new Map(this.doctors().map((doctor) => [doctor.id, doctor]));
          const now = Date.now();
          this.slots.set(
            result.items
              .filter((slot) => new Date(slot.startsAtUtc).getTime() > now)
              .map((slot) => {
                const doctor = doctorById.get(slot.doctorId);
                const doctorName = doctor?.fullName ?? 'Clinic doctor';
                return {
                  id: slot.id,
                  doctorId: slot.doctorId,
                  doctorName,
                  doctorSpecialty: doctor?.specialty ?? null,
                  doctorPhotoUrl: doctor?.photoUrl ?? null,
                  initials: initialsOf(doctorName),
                  startsAtUtc: slot.startsAtUtc,
                  time: formatSlotTime(slot.startsAtUtc),
                  hour: Number(formatClinicTime(slot.startsAtUtc).slice(0, 2)),
                  conflict: this.existingStarts().has(new Date(slot.startsAtUtc).getTime()),
                };
              }),
          );
          this.total.set(Number(result.total) || this.slots().length);
          this.searchedDate.set(date);
          this.searched.set(true);
        },
        error: (error: unknown) => {
          const apiError = error as ApiError;
          this.slots.set([]);
          this.searched.set(true);
          this.searchedDate.set(date);
          this.unavailable.set(isServiceUnavailable(error));
          this.error.set(this.messageFor(apiError));
        },
      });
  }

  private messageFor(error: ApiError): string {
    if (error?.code === 'invalid_date' || error?.code === 'invalid_doctor_id') {
      return 'Check the date and doctor, then search again.';
    }
    if (error?.kind === 'network') return 'Check your connection and try again.';
    if (error?.status === 429) return 'Too many searches. Wait a moment and try again.';
    return 'The schedule did not respond. Try again in a moment.';
  }
}

const slotTimeFormat = new Intl.DateTimeFormat('en-US', {
  timeZone: CLINIC_TIME_ZONE,
  hour: 'numeric',
  minute: '2-digit',
  hour12: true,
});

/** 12-hour clinic time for patients, e.g. "9:00 am". */
function formatSlotTime(value: string): string {
  return slotTimeFormat
    .format(new Date(value))
    .replace(/\u202f/g, ' ')
    .replace(/\s(AM|PM)$/, (suffix) => suffix.toLowerCase());
}

function initialsOf(name: string): string {
  const parts = name.replace(/^Dr\.?\s*/i, '').trim().split(/\s+/).filter(Boolean);
  if (parts.length === 0) return 'DR';
  return (parts[0][0] + (parts.length > 1 ? parts[parts.length - 1][0] : '')).toUpperCase();
}
