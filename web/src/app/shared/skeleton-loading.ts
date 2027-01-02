import { DestroyRef, Signal, computed, inject, signal } from '@angular/core';

/** Delay before skeleton is revealed; matches the 150ms reveal in styles.css. */
export const SKELETON_REVEAL_DELAY_MS = 150;
/** Minimum time skeleton stays visible once revealed. */
export const SKELETON_MIN_VISIBLE_MS = 250;

export interface SkeletonLoading {
  /** Actual request state, available immediately for busy/disabled states. */
  readonly loading: Signal<boolean>;
  /** Whether the route's skeleton markup should render. */
  readonly visible: Signal<boolean>;
  start(): void;
  stop(): void;
}

/**
 * Owns loading visibility timing so each screen keeps its own skeleton markup
 * without flashing on fast responses or vanishing before users can read it.
 */
export function createSkeletonLoading(isEmpty: () => boolean = () => true): SkeletonLoading {
  const loading = signal(true);
  const active = signal(isEmpty());
  const holding = signal(false);
  let shownAt = Date.now();
  let holdTimer: ReturnType<typeof setTimeout> | null = null;
  const destroyRef = inject(DestroyRef, { optional: true });

  const clearHold = () => {
    if (holdTimer !== null) {
      clearTimeout(holdTimer);
      holdTimer = null;
    }
  };

  const start = () => {
    clearHold();
    const show = isEmpty();
    active.set(show);
    holding.set(false);
    loading.set(true);
    if (show) shownAt = Date.now();
  };

  const stop = () => {
    if (!loading()) return;
    loading.set(false);
    if (!active()) return;
    const elapsed = Date.now() - shownAt;
    if (elapsed < SKELETON_REVEAL_DELAY_MS) {
      active.set(false);
      return;
    }
    const remaining = SKELETON_REVEAL_DELAY_MS + SKELETON_MIN_VISIBLE_MS - elapsed;
    if (remaining <= 0) {
      active.set(false);
      return;
    }
    holding.set(true);
    holdTimer = setTimeout(() => {
      holdTimer = null;
      holding.set(false);
      active.set(false);
    }, remaining);
  };

  const visible = computed(() => active() && (loading() || holding()));

  destroyRef?.onDestroy(clearHold);

  return { loading: loading.asReadonly(), visible, start, stop };
}
