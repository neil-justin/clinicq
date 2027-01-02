import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormControl, ReactiveFormsModule } from '@angular/forms';
import { MatDatepickerModule } from '@angular/material/datepicker';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { finalize } from 'rxjs';
import { ClinicApi, toApiError } from '../../core/api/clinic-api';
import { SERVICE_UNAVAILABLE_MESSAGE, isServiceUnavailable } from '../../core/api/service-errors';
import type { SlotListItemResponse } from '../../core/api/generated/models';
import { clinicToday, formatDateOnly, formatClinicTime, fromIsoDate, toIsoDate } from '../../shared/patient-format';
import { ServiceUnavailableAlert } from '../../shared/service-unavailable-alert';

interface SlotGroup {
  label: string;
  slots: SlotListItemResponse[];
  openCount: number;
}

@Component({
  selector: 'app-staff-schedule',
  imports: [ReactiveFormsModule, MatDatepickerModule, MatFormFieldModule, MatInputModule, ServiceUnavailableAlert],
  templateUrl: './schedule.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Schedule implements OnInit {
  private readonly api = inject(ClinicApi);
  readonly date = signal(toIsoDate(clinicToday()));
  readonly dateControl = new FormControl<Date>(fromIsoDate(toIsoDate(clinicToday())) ?? clinicToday(), {
    nonNullable: true,
  });
  readonly slots = signal<SlotListItemResponse[]>([]);
  readonly loading = signal(true);
  readonly error = signal<string | null>(null);
  readonly unavailable = signal(false);
  readonly formatClinicTime = formatClinicTime;

  readonly dateLabel = computed(() => {
    const parsed = fromIsoDate(this.date());
    return parsed ? formatDateOnly(parsed) : this.date();
  });
  readonly groups = computed<SlotGroup[]>(() => {
    const morning: SlotListItemResponse[] = [];
    const afternoon: SlotListItemResponse[] = [];
    for (const slot of this.slots()) {
      const hour = Number(formatClinicTime(slot.startsAtUtc).slice(0, 2));
      (hour < 12 ? morning : afternoon).push(slot);
    }
    return [
      { label: 'Morning', slots: morning, openCount: morning.filter((slot) => !slot.isBooked).length },
      { label: 'Afternoon', slots: afternoon, openCount: afternoon.filter((slot) => !slot.isBooked).length },
    ].filter((group) => group.slots.length > 0);
  });

  ngOnInit(): void {
    this.load();
  }

  onDatePicked(value: Date | null): void {
    if (!value) return;
    this.date.set(toIsoDate(value));
    this.load();
  }

  moveDay(days: number): void {
    const current = fromIsoDate(this.date()) ?? clinicToday();
    const next = new Date(current);
    next.setDate(next.getDate() + days);
    this.applyDate(next);
  }

  today(): void {
    this.applyDate(clinicToday());
  }

  private applyDate(next: Date): void {
    this.date.set(toIsoDate(next));
    this.dateControl.setValue(next, { emitEvent: false });
    this.load();
  }

  load(): void {
    this.loading.set(true);
    this.error.set(null);
    this.unavailable.set(false);
    this.api
      .listStaffSlots({ date: this.date(), pageSize: 100 })
      .pipe(finalize(() => this.loading.set(false)))
      .subscribe({
        next: (page) => this.slots.set(page.items),
        error: (error: unknown) => {
          const apiError = toApiError(error);
          this.unavailable.set(isServiceUnavailable(error));
          this.error.set(
            this.unavailable()
              ? SERVICE_UNAVAILABLE_MESSAGE
              : apiError.kind === 'network'
                ? 'Check your connection and try again.'
                : 'Could not load the schedule. Try again.',
          );
        },
      });
  }
}
