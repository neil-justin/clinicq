import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { finalize } from 'rxjs';
import { ClinicApi, toApiError } from '../../core/api/clinic-api';
import { SERVICE_UNAVAILABLE_MESSAGE, isServiceUnavailable } from '../../core/api/service-errors';
import type { SlotListItemResponse } from '../../core/api/generated/models';
import { clinicToday, formatDateOnly, formatClinicTime, fromIsoDate, toIsoDate } from '../../shared/patient-format';
import { ServiceUnavailableAlert } from '../../shared/service-unavailable-alert';
import { createSkeletonLoading } from '../../shared/skeleton-loading';

interface SlotGroup {
  label: string;
  slots: SlotListItemResponse[];
  openCount: number;
}

@Component({
  selector: 'app-staff-schedule',
  imports: [ServiceUnavailableAlert],
  templateUrl: './schedule.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Schedule implements OnInit {
  private readonly api = inject(ClinicApi);
  readonly date = signal(toIsoDate(clinicToday()));
  readonly slots = signal<SlotListItemResponse[]>([]);
  private readonly skeleton = createSkeletonLoading(() => this.slots().length === 0);
  readonly loading = this.skeleton.loading;
  readonly skeletonVisible = this.skeleton.visible;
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

  setDate(value: string): void {
    if (!value) return;
    this.date.set(value);
    this.load();
  }

  moveDay(days: number): void {
    const current = fromIsoDate(this.date()) ?? clinicToday();
    const next = new Date(current);
    next.setDate(next.getDate() + days);
    this.date.set(toIsoDate(next));
    this.load();
  }

  today(): void {
    this.date.set(toIsoDate(clinicToday()));
    this.load();
  }

  load(): void {
    this.skeleton.start();
    this.error.set(null);
    this.unavailable.set(false);
    this.api
      .listStaffSlots({ date: this.date(), pageSize: 100 })
      .pipe(finalize(() => this.skeleton.stop()))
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
