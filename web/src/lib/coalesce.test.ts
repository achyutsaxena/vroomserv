import { describe, expect, it } from 'vitest';
import { coalesce } from './coalesce.ts';

describe('coalesce', () => {
  it('runs once more, not once per call, after calls made while running', async () => {
    const finish: (() => void)[] = [];
    const load = coalesce(() => new Promise<void>((done) => finish.push(done)));
    const first = load();
    void load();
    void load();
    expect(finish).toHaveLength(1);
    finish[0]!();
    await new Promise((done) => setTimeout(done));
    expect(finish).toHaveLength(2);
    finish[1]!();
    await first;
    expect(finish).toHaveLength(2);
    void load();
    expect(finish).toHaveLength(3);
  });
});
