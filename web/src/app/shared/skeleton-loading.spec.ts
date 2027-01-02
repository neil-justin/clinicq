import { TestBed } from '@angular/core/testing';
import {
  createSkeletonLoading,
  SKELETON_MIN_VISIBLE_MS,
  SKELETON_REVEAL_DELAY_MS,
} from './skeleton-loading';

describe('Skeleton loading', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date('2027-01-01T00:00:00Z'));
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  function create(isEmpty?: () => boolean) {
    return TestBed.runInInjectionContext(() => createSkeletonLoading(isEmpty));
  }

  it('hides skeleton immediately when data finishes before reveal delay', () => {
    const skeleton = create();
    expect(skeleton.visible()).toBe(true);

    vi.advanceTimersByTime(SKELETON_REVEAL_DELAY_MS - 1);
    skeleton.stop();

    expect(skeleton.loading()).toBe(false);
    expect(skeleton.visible()).toBe(false);
  });

  it('keeps skeleton visible for the minimum time after reveal', () => {
    const skeleton = create();
    vi.advanceTimersByTime(SKELETON_REVEAL_DELAY_MS + 50);
    skeleton.stop();

    expect(skeleton.loading()).toBe(false);
    expect(skeleton.visible()).toBe(true);

    vi.advanceTimersByTime(SKELETON_MIN_VISIBLE_MS - 50 - 1);
    expect(skeleton.visible()).toBe(true);

    vi.advanceTimersByTime(1);
    expect(skeleton.visible()).toBe(false);
  });

  it('hides skeleton immediately when data finishes after minimum time elapsed', () => {
    const skeleton = create();
    vi.advanceTimersByTime(SKELETON_REVEAL_DELAY_MS + SKELETON_MIN_VISIBLE_MS);
    skeleton.stop();

    expect(skeleton.loading()).toBe(false);
    expect(skeleton.visible()).toBe(false);
  });

  it('does not show skeleton when reloading with existing content', () => {
    const skeleton = create(() => false);
    expect(skeleton.loading()).toBe(true);
    expect(skeleton.visible()).toBe(false);

    skeleton.stop();
    expect(skeleton.loading()).toBe(false);
    expect(skeleton.visible()).toBe(false);
  });

  it('cancels pending hide when a new load starts during the hold', () => {
    const skeleton = create();
    vi.advanceTimersByTime(SKELETON_REVEAL_DELAY_MS + 50);
    skeleton.stop();
    vi.advanceTimersByTime(100);

    skeleton.start();
    vi.advanceTimersByTime(SKELETON_MIN_VISIBLE_MS);
    expect(skeleton.visible()).toBe(true);

    vi.advanceTimersByTime(50);
    skeleton.stop();
    expect(skeleton.visible()).toBe(true);

    vi.advanceTimersByTime(SKELETON_MIN_VISIBLE_MS);
    expect(skeleton.visible()).toBe(false);
  });
});
