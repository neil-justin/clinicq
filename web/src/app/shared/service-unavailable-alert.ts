import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { SERVICE_UNAVAILABLE_MESSAGE } from '../core/api/service-errors';

/** Shared terminal state when the API could not be reached before the retry window ended. */
@Component({
  selector: 'app-service-unavailable-alert',
  template: `
    <div class="alert alert--error" role="alert">
      <h2>Service is still waking up</h2>
      <p>{{ message }}</p>
      <button class="btn btn-secondary btn-small" type="button" (click)="retry.emit()" [disabled]="busy()">
        {{ busy() ? 'Trying…' : 'Try again' }}
      </button>
    </div>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ServiceUnavailableAlert {
  readonly message = SERVICE_UNAVAILABLE_MESSAGE;
  readonly busy = input(false);
  readonly retry = output<void>();
}
