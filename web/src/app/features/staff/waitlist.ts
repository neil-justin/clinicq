import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { finalize } from 'rxjs';
import { ClinicApi, toApiError } from '../../core/api/clinic-api';
import { isServiceUnavailable } from '../../core/api/service-errors';
import type { WaitlistResponse } from '../../core/api/generated/models';
import { formatClinicDate, formatDateOnly, fromIsoDate } from '../../shared/patient-format';
import { ServiceUnavailableAlert } from '../../shared/service-unavailable-alert';
import { createSkeletonLoading } from '../../shared/skeleton-loading';

interface WaitlistGroup {
  doctorId: string;
  doctorName: string;
  items: WaitlistResponse[];
}

@Component({
  selector: 'app-staff-waitlist',
  imports: [ServiceUnavailableAlert],
  templateUrl: './waitlist.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Waitlist implements OnInit {
  private readonly api = inject(ClinicApi);
  readonly items = signal<WaitlistResponse[]>([]);
  private readonly skeleton = createSkeletonLoading(() => this.items().length === 0);
  readonly loading = this.skeleton.loading;
  readonly skeletonVisible = this.skeleton.visible;
  readonly error = signal<string | null>(null);
  readonly unavailable = signal(false);
  readonly page = signal(1);
  readonly total = signal(0);
  readonly totalPages = signal(1);
  readonly pageSize = 10;
  readonly formatClinicDate = formatClinicDate;

  readonly groups = computed<WaitlistGroup[]>(() => {
    const byDoctor = new Map<string, WaitlistGroup>();
    for (const entry of this.items()) {
      const group = byDoctor.get(entry.doctorId) ?? {
        doctorId: entry.doctorId,
        doctorName: entry.doctorName,
        items: [],
      };
      group.items.push(entry);
      byDoctor.set(entry.doctorId, group);
    }
    return [...byDoctor.values()].map((group) => ({
      ...group,
      items: [...group.items].sort((a, b) => Number(a.position) - Number(b.position)),
    }));
  });

  ngOnInit(): void {
    this.load();
  }

  load(): void {
    this.skeleton.start();
    this.error.set(null);
    this.unavailable.set(false);
    this.api
      .listWaitlist({ page: this.page(), pageSize: this.pageSize })
      .pipe(finalize(() => this.skeleton.stop()))
      .subscribe({
        next: (result) => {
          this.items.set(result.items);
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
                : 'Could not load the waitlist. Try again.',
          );
        },
      });
  }

  requestedLabel(value: string): string {
    const date = new Date(value);
    return Number.isNaN(date.getTime()) ? value : formatDateOnly(fromIsoDate(formatClinicDate(date)) ?? date);
  }

  go(page: number): void {
    this.page.set(page);
    this.load();
  }
}
