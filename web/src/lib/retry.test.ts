import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { retryUrl, startRetry } from './retry.ts';

beforeEach(() => vi.useFakeTimers());
afterEach(() => vi.useRealTimers());

const probeThatLoadsOn = (good: number) =>
  vi.fn((attempt: number, done: (loaded: boolean) => void) => done(attempt === good));

describe('picture retry', () => {
  it('tries every five seconds until it loads, then stops', () => {
    const probe = probeThatLoadsOn(3);
    const loaded = vi.fn();
    startRetry(probe, loaded);
    vi.advanceTimersByTime(4999);
    expect(probe).not.toHaveBeenCalled();
    vi.advanceTimersByTime(60_000);
    expect(probe).toHaveBeenCalledTimes(3);
    expect(loaded).toHaveBeenCalledExactlyOnceWith(3);
    expect(vi.getTimerCount()).toBe(0);
  });

  it('gives up after about three minutes', () => {
    const probe = probeThatLoadsOn(0);
    startRetry(probe, vi.fn());
    vi.advanceTimersByTime(10 * 60_000);
    expect(probe).toHaveBeenCalledTimes(36);
    expect(vi.getTimerCount()).toBe(0);
  });

  it('does nothing more once stopped, even if a try is still loading', () => {
    let finish: ((loaded: boolean) => void) | undefined;
    const loaded = vi.fn();
    const stop = startRetry((_, done) => (finish = done), loaded);
    vi.advanceTimersByTime(5000);
    stop();
    finish?.(true);
    expect(loaded).not.toHaveBeenCalled();
    expect(vi.getTimerCount()).toBe(0);
  });

  it('asks for a new address each time', () => {
    expect(retryUrl('/api/thumbs/ab', 0)).toBe('/api/thumbs/ab');
    expect(retryUrl('/api/thumbs/ab', 2)).toBe('/api/thumbs/ab?retry=2');
  });
});
