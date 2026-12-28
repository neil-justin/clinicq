import { ChangeDetectionStrategy, Component, input } from '@angular/core';

@Component({
  selector: 'app-page-placeholder',
  template: `
    <article class="page" aria-labelledby="page-heading">
      <p class="page__section">{{ section() }}</p>
      <h1 id="page-heading">{{ heading() }}</h1>
      <p class="page__description">{{ description() }}</p>
    </article>
  `,
  styles: `
    .page {
      max-width: 46rem;
    }

    .page__section {
      margin: 0 0 0.5rem;
      color: var(--color-primary);
      font-size: 0.875rem;
      font-weight: 700;
      letter-spacing: 0.08em;
      text-transform: uppercase;
    }

    h1 {
      margin: 0 0 1rem;
      font-size: clamp(1.875rem, 4vw, 2.5rem);
      line-height: 1.15;
      letter-spacing: -0.02em;
    }

    .page__description {
      margin: 0;
      max-width: 40rem;
      color: var(--color-muted);
      font-size: 1.125rem;
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PagePlaceholder {
  readonly heading = input.required<string>();
  readonly description = input.required<string>();
  readonly section = input.required<string>();
}
