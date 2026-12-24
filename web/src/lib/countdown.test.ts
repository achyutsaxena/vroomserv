import { describe, expect, it } from 'vitest';
import { formatDuration, remainingSeconds } from './countdown.ts';
import { errorFromBody } from './download.ts';
import { formatBytes, joinWords } from './format.ts';

describe('countdown', () => {
  it('counts down from when the status arrived', () => {
    expect(remainingSeconds(402, 1000, 1000)).toBe(402);
    expect(remainingSeconds(402, 1000, 3500)).toBe(400);
  });

  it('stops at zero and ignores a clock that went back', () => {
    expect(remainingSeconds(3, 0, 60_000)).toBe(0);
    expect(remainingSeconds(3, 5000, 0)).toBe(3);
  });

  it('formats minutes and hours', () => {
    expect(formatDuration(402)).toBe('06:42');
    expect(formatDuration(3661)).toBe('1:01:01');
  });
});

describe('text', () => {
  it('formats sizes and lists', () => {
    expect(formatBytes(1.7 * 1024 ** 3)).toBe('1.7 GB');
    expect(formatBytes(966 * 1024 ** 2)).toBe('966 MB');
    expect(joinWords(['1 track', '2 cars'])).toBe('1 track and 2 cars');
  });
});

describe('download errors', () => {
  it('reads the message, with a fallback', () => {
    expect(errorFromBody('{"message":"Vroom Helper did not send the files."}')).toBe('Vroom Helper did not send the files.');
    expect(errorFromBody('<h1>Bad gateway</h1>')).toBe('The download failed. Try again in a moment.');
  });
});
