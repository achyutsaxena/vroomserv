import { describe, expect, it } from 'vitest';
import { layoutPart } from './format.ts';

describe('layoutPart', () => {
  it.each([
    ['Road Atlanta', 'Road Atlanta Grand Prix', 'Grand Prix'],
    ['Nordschleife', 'Nordschleife - Endurance', 'Endurance'],
    ['VIR', 'VIR Full Course', 'Full Course'],
    ['Silverstone', 'Silverstone GP', 'GP'],
    ['Silverstone', 'silverstone: National', 'National'],
    ['Spa', 'Spanish', 'Spanish'],
    ['Spa', 'Spa', ''],
    ['Monza', 'Junior', 'Junior'],
  ])('%s, %s', (track, layout, part) => {
    expect(layoutPart(track, layout)).toBe(part);
  });
});
