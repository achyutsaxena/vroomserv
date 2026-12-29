import { describe, expect, it } from 'vitest';
import type { Car, EventInput, Track } from '../api/types.ts';
import {
  addCar, changedSettings, maxSlots, normaliseTime, replacesVersion, setCount, slotCount, toEventInput,
  trimSkins, validate,
} from './eventForm.ts';
import { defaultWeather } from './weather.ts';

const input = (): EventInput => ({
  name: ' Night race ',
  trackId: 'atlanta',
  layoutId: 'gp',
  cars: [{ carId: 'auriel', count: 4, skins: [] }],
  sessions: {
    booking: { enabled: false, minutes: 10 },
    practice: { enabled: true, minutes: 10, open: true },
    qualify: { enabled: true, minutes: 10, open: true },
    race: { enabled: true, mode: 'laps', laps: 15, minutes: 20, waitSeconds: 60, open: true },
  },
  timeOfDay: '14:00',
  weathers: [{ ...defaultWeather }],
  csp: { required: true, minVersion: 2000 },
  settings: {},
});

const tracks: Track[] = [
  { id: 'atlanta', version: 't', owners: [1], name: 'Road Atlanta', original: false, sizeBytes: 1, layouts: [{ id: 'gp', name: 'Grand Prix', pitboxes: 6 }] },
];
const cars: Car[] = [{ id: 'auriel', version: 'a', owners: [1], name: 'Auriel', original: false, sizeBytes: 1, skinCount: 8 }];

describe('slots', () => {
  it('adds one car, then more of the same car', () => {
    const once = addCar({ ...input(), cars: [] }, 'auriel');
    expect(once.cars).toEqual([{ carId: 'auriel', count: 1, skins: [] }]);
    expect(slotCount(addCar(once, 'auriel').cars)).toBe(2);
  });

  it('keeps one version of a car: choosing the other replaces it, with the same number', () => {
    const start = { ...input(), cars: [{ carId: 'auriel', version: 'a', count: 3, skins: ['x'] }] };
    expect(replacesVersion(start, 'auriel', 'b')).toBe(true);
    expect(addCar(start, 'auriel', 'b').cars).toEqual([{ carId: 'auriel', version: 'b', count: 3, skins: [] }]);
    expect(replacesVersion(start, 'auriel', 'a')).toBe(false);
    expect(addCar(start, 'auriel', 'a').cars[0]).toMatchObject({ version: 'a', count: 4, skins: ['x'] });
  });

  it('fills in the version of a car that had none', () => {
    const start = { ...input(), cars: [{ carId: 'auriel', version: null, count: 1, skins: [] }] };
    expect(replacesVersion(start, 'auriel', 'b')).toBe(false);
    expect(addCar(start, 'auriel', 'b').cars[0]).toMatchObject({ version: 'b', count: 2 });
  });

  it('removes the car at zero and drops skins beyond the count', () => {
    const start = { ...input(), cars: [{ carId: 'auriel', count: 2, skins: ['a', 'b'] }] };
    expect(setCount(start, 'auriel', 1).cars[0]?.skins).toEqual(['a']);
    expect(setCount(start, 'auriel', 0).cars).toEqual([]);
  });

  it('limits to the pit boxes and never above 64', () => {
    expect(maxSlots(tracks[0]!.layouts[0])).toBe(6);
    expect(maxSlots({ id: '', name: '', pitboxes: 120 })).toBe(64);
    expect(maxSlots({ id: '', name: '' })).toBe(64);
  });
});

describe('form to EventInput', () => {
  it('trims the name and keeps skins by position, without trailing automatic ones', () => {
    const form = { ...input(), cars: [{ carId: 'auriel', count: 4, skins: ['', 'b', '', ''] }] };
    const body = toEventInput(form);
    expect(body.name).toBe('Night race');
    expect(body.cars[0]?.skins).toEqual(['', 'b']);
  });

  it('sends no version where the race files are not known yet', () => {
    const form = { ...input(), trackVersion: '', cars: [{ carId: 'auriel', version: '', count: 1, skins: [] }] };
    const body = toEventInput(form);
    expect(body.trackVersion).toBeNull();
    expect(body.cars[0]).toEqual({ carId: 'auriel', count: 1, skins: [] });
  });

  it('cuts seconds off the time of day', () => {
    expect(toEventInput({ ...input(), timeOfDay: '09:30:00' }).timeOfDay).toBe('09:30');
  });

  it('reads loosely typed times', () => {
    expect(normaliseTime('9')).toBe('09:00');
    expect(normaliseTime('930')).toBe('09:30');
    expect(normaliseTime('18.45')).toBe('18:45');
    expect(normaliseTime('25:00')).toBeNull();
    expect(validate({ ...input(), timeOfDay: 'noon' }, tracks, cars).timeOfDay).toBeDefined();
  });

  it('sends whole numbers, with nothing left empty', () => {
    const form = input();
    form.sessions.booking.minutes = Number.NaN;
    form.weathers = [{ ...defaultWeather, ambient: 21.6 }];
    const body = toEventInput(form);
    expect(body.sessions.booking.minutes).toBe(0);
    expect(body.weathers[0]?.ambient).toBe(22);
  });

  it('refuses a track without layouts', () => {
    const bare = [{ ...tracks[0]!, layouts: [] }];
    expect(validate(input(), bare, cars).track).toBe('This track has no layout that can be raced.');
  });

  it('fills gaps in the skin list', () => {
    const sparse: string[] = [];
    sparse[2] = 'c';
    expect(trimSkins(sparse, 4)).toEqual(['', '', 'c']);
  });
});

describe('validation', () => {
  it('accepts a complete event', () => {
    expect(validate(input(), tracks, cars)).toEqual({});
  });

  it('asks for a name, track and car', () => {
    const errors = validate({ ...input(), name: ' ', trackId: '', cars: [] }, tracks, cars);
    expect(Object.keys(errors).sort()).toEqual(['cars', 'name', 'track']);
  });

  it('reports too many slots for the layout', () => {
    const form = { ...input(), cars: [{ carId: 'auriel', count: 8, skins: [] }] };
    expect(validate(form, tracks, cars).cars).toBe('This layout has 6 pit boxes. Remove 2 of the cars.');
  });

  it('keeps the saved slot number while the cars stay, as for imported events', () => {
    const form = { ...input(), cars: [{ carId: 'auriel', count: 39, skins: [] }] };
    const saved = { input: form, slots: 6 };
    expect(validate(form, tracks, cars, [], saved)).toEqual({});
    const changed = { ...form, cars: [{ carId: 'auriel', count: 38, skins: [] }] };
    expect(validate(changed, tracks, cars, [], saved).cars).toBe('This layout has 6 pit boxes. Remove 32 of the cars.');
  });

  it('refuses a car with a problem', () => {
    const broken = [{ ...cars[0]!, problem: 'It has no data.acd file.' }];
    expect(validate(input(), tracks, broken).cars).toContain('data.acd');
  });

  it('allows night only with a CSP weather', () => {
    const night = { ...input(), timeOfDay: '23:00' };
    expect(validate(night, tracks, cars).timeOfDay).toBeDefined();
    const csp = { ...night, weathers: [{ ...defaultWeather, cspType: 15 }] };
    expect(validate(csp, tracks, cars).timeOfDay).toBeUndefined();
  });

  it('checks numbers against the settings schema', () => {
    const schema = [{ title: 'x', fields: [{ key: 'SERVER.FUEL_RATE', label: 'Fuel', type: 'number' as const, max: 500 }] }];
    const form = { ...input(), settings: { 'SERVER.FUEL_RATE': '900' } };
    expect(validate(form, tracks, cars, schema)['SERVER.FUEL_RATE']).toBe('The highest is 500.');
    expect(changedSettings(form, input(), schema)).toBe(1);
  });
});
