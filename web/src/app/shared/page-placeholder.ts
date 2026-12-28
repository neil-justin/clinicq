import { ChangeDetectionStrategy, Component, input } from '@angular/core';

@Component({
  selector: 'app-page-placeholder',
  template: `
    <article aria-labelledby="page-heading">
      <p>{{ section() }}</p>
      <h1 id="page-heading">{{ path() }}</h1>
    </article>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PagePlaceholder {
  readonly path = input.required<string>();
  readonly section = input.required<string>();
}
