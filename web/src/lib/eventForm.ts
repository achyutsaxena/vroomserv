import type { Car, EventCar, EventInput, Layout, SettingGroup, Track } from '../api/types.ts';
import { findEntry } from './library.ts';

export const MAX_SLOTS = 64;

export function slotCount(cars: EventCar[]): number {
  return cars.reduce((sum, car) => sum + car.count, 0);
}

/** The same cars, numbers and skins, in the same order. */
export function sameCars(a: EventCar[], b: EventCar[]): boolean {
  const key = (cars: EventCar[]) =>
    JSON.stringify(cars.map((c) => [c.carId, c.version ?? null, c.count, trimSkins(c.skins, c.count)]));
  return key(a) === key(b);
}

/**
 * As the server does: while an event's cars stay as saved, its slot number stays too (an imported
 * event can have fewer slots than cars listed), and content that is unchanged is not checked again.
 */
export function savedContent(form: EventInput, saved?: { input: EventInput; slots: number }) {
  const cars = saved !== undefined && sameCars(form.cars, saved.input.cars);
  return {
    slots: cars ? saved.slots : slotCount(form.cars),
    unchanged:
      cars &&
      saved.input.trackId === form.trackId &&
      (saved.input.trackVersion ?? null) === (form.trackVersion ?? null) &&
      saved.input.layoutId === form.layoutId,
  };
}

export function findLayout(track: Track | undefined, layoutId: string): Layout | undefined {
  return track?.layouts.find((l) => l.id === layoutId) ?? track?.layouts[0];
}

export function maxSlots(layout: Layout | undefined): number {
  return Math.min(MAX_SLOTS, layout?.pitboxes || MAX_SLOTS);
}

/** True when the event holds this car in another version than the one being chosen. */
export function replacesVersion(input: EventInput, carId: string, version?: string): boolean {
  const held = input.cars.find((c) => c.carId === carId)?.version;
  return held != null && version !== undefined && held !== version;
}

/** An event holds one version of an id, so another version takes the first one's place. */
export function addCar(input: EventInput, carId: string, version?: string): EventInput {
  const chosen = version === undefined ? {} : { version };
  const existing = input.cars.find((c) => c.carId === carId);
  if (!existing) return { ...input, cars: [...input.cars, { carId, ...chosen, count: 1, skins: [] }] };
  const replacing = replacesVersion(input, carId, version);
  const cars = input.cars.map((c) => (c === existing ? { ...c, ...chosen, skins: replacing ? [] : c.skins } : c));
  const updated = { ...input, cars };
  return replacing ? updated : setCount(updated, carId, existing.count + 1);
}

/** A count of zero removes the car. */
export function setCount(input: EventInput, carId: string, count: number): EventInput {
  const cars = input.cars.flatMap((car) => {
    if (car.carId !== carId) return [car];
    if (count < 1) return [];
    return [{ ...car, count: Math.min(count, MAX_SLOTS), skins: car.skins.slice(0, count) }];
  });
  return { ...input, cars };
}

/** Drops skins beyond the count and trailing automatic entries; gaps become "". */
export function trimSkins(skins: (string | undefined)[], count: number): string[] {
  const list = Array.from({ length: Math.min(count, skins.length) }, (_, i) => skins[i] ?? '');
  while (list.length && !list[list.length - 1]) list.pop();
  return list;
}

/** "9", "930" and "9:30" all become "09:30" style. Null when it is not a time. */
export function normaliseTime(text: string): string | null {
  const match = /^\s*(\d{1,2})(?:[:.]?(\d{2}))?\s*$/.exec(text);
  if (!match) return null;
  const hours = Number(match[1]);
  const minutes = Number(match[2] ?? 0);
  if (hours > 23 || minutes > 59) return null;
  return `${String(hours).padStart(2, '0')}:${String(minutes).padStart(2, '0')}`;
}

/** The server takes whole numbers only, and an empty box is not a number. */
const whole0 = (n: number) => (Number.isFinite(n) ? Math.round(n) : 0);

/** An entry whose race files are not known yet has an empty version, which is not sent. */
const car = ({ version, ...rest }: EventCar): EventCar => ({
  ...rest,
  ...(version ? { version } : {}),
  skins: trimSkins(rest.skins, rest.count),
});

/** The form's state as the body to send. */
export function toEventInput(form: EventInput): EventInput {
  const { booking, practice, qualify, race } = form.sessions;
  return {
    ...form,
    name: form.name.trim(),
    timeOfDay: normaliseTime(form.timeOfDay.slice(0, 5)) ?? form.timeOfDay,
    trackVersion: form.trackVersion || null,
    cars: form.cars.map(car),
    sessions: {
      booking: { ...booking, minutes: whole0(booking.minutes) },
      practice: { ...practice, minutes: whole0(practice.minutes) },
      qualify: { ...qualify, minutes: whole0(qualify.minutes) },
      race: { ...race, laps: whole0(race.laps), minutes: whole0(race.minutes), waitSeconds: whole0(race.waitSeconds) },
    },
    weathers: form.weathers.map((w) => ({
      ...w,
      ambient: whole0(w.ambient),
      road: whole0(w.road),
      ambientVariation: whole0(w.ambientVariation),
      roadVariation: whole0(w.roadVariation),
      windMin: whole0(w.windMin),
      windMax: whole0(w.windMax),
      windDirection: whole0(w.windDirection),
      windDirectionVariation: whole0(w.windDirectionVariation),
    })),
    csp: { required: form.csp.required, minVersion: whole0(form.csp.minVersion) },
  };
}

export type Errors = Partial<
  Record<
    'name' | 'track' | 'cars' | 'sessions' | 'booking' | 'practice' | 'qualify' | 'race' | 'timeOfDay' | 'csp',
    string
  >
> &
  Record<string, string>;

const atLeast = (n: number, min: number) => Number.isInteger(n) && n >= min;

export function validate(
  form: EventInput,
  tracks: Track[],
  cars: Car[],
  schema: SettingGroup[] = [],
  saved?: { input: EventInput; slots: number },
): Errors {
  const errors: Errors = {};
  if (!form.name.trim()) errors.name = 'Give the event a name.';

  // A version nobody has any more still has its id in the catalogue; the server decides on saving.
  const track = findEntry(tracks, form.trackId, form.trackVersion) ?? findEntry(tracks, form.trackId);
  if (!form.trackId) errors.track = 'Choose a track.';
  else if (tracks.length && !track) errors.track = 'This track is not in the catalogue any more.';
  else if (track && !track.layouts.length) errors.track = 'This track has no layout that can be raced.';

  const { slots, unchanged } = savedContent(form, saved);
  const layout = findLayout(track, form.layoutId);
  const limit = maxSlots(layout);
  const unusable = form.cars
    .map((c) => findEntry(cars, c.carId, c.version))
    .find((car) => car?.problem);
  const missing = cars.length > 0 && form.cars.some((c) => !cars.some((car) => car.id === c.carId));
  if (slots < 1) errors.cars = 'Add at least one car.';
  else if (unusable) errors.cars = `Remove ${unusable.name}. ${unusable.problem}`;
  else if (missing) errors.cars = 'Remove the cars that are not in the catalogue any more.';
  else if (slots > limit) {
    errors.cars =
      limit === MAX_SLOTS
        ? `An event can have at most ${MAX_SLOTS} slots.`
        : `This layout has ${limit} pit boxes. Remove ${slots - limit} of the cars.`;
  }

  if (unchanged && slots >= 1) {
    delete errors.track;
    delete errors.cars;
  }

  const { booking, practice, qualify, race } = form.sessions;
  if (!practice.enabled && !qualify.enabled && !race.enabled) {
    errors.sessions = 'Turn on practice, qualifying or the race.';
  }
  if (booking.enabled && !atLeast(booking.minutes, 1)) errors.booking = 'Enter the minutes.';
  if (practice.enabled && !atLeast(practice.minutes, 1)) errors.practice = 'Enter the minutes.';
  if (qualify.enabled && !atLeast(qualify.minutes, 1)) errors.qualify = 'Enter the minutes.';
  if (race.enabled) {
    if (race.mode === 'laps' && !atLeast(race.laps, 1)) errors.race = 'Enter the laps.';
    if (race.mode === 'time' && !atLeast(race.minutes, 1)) errors.race = 'Enter the minutes.';
  }

  const time = /^(\d{2}):(\d{2})$/.exec(normaliseTime(form.timeOfDay.slice(0, 5)) ?? '');
  if (!time) errors.timeOfDay = 'Enter a time like 14:00.';
  else if (!form.weathers.some((w) => w.cspType != null)) {
    const minutes = Number(time[1]) * 60 + Number(time[2]);
    if (minutes < 8 * 60 || minutes > 18 * 60) errors.timeOfDay = 'Use 08:00 to 18:00, or a CSP weather.';
  }

  if (form.csp.required && !/^\d+$/.test(String(form.csp.minVersion))) {
    errors.csp = 'Enter the CSP build number.';
  }

  for (const field of schema.flatMap((g) => g.fields)) {
    const value = form.settings[field.key];
    if (field.type !== 'number' || value === undefined) continue;
    const n = Number(value);
    if (value.trim() === '' || !Number.isFinite(n)) errors[field.key] = 'Enter a number.';
    else if (field.min != null && n < field.min) errors[field.key] = `The lowest is ${field.min}.`;
    else if (field.max != null && n > field.max) errors[field.key] = `The highest is ${field.max}.`;
  }
  return errors;
}

export function defaultSetting(value: string | number | boolean | null | undefined): string {
  if (value === null || value === undefined) return '';
  if (typeof value === 'boolean') return value ? '1' : '0';
  return String(value);
}

/** How many Advanced settings differ from the usual values. */
export function changedSettings(form: EventInput, usual: EventInput, schema: SettingGroup[]): number {
  return schema
    .flatMap((g) => g.fields)
    .filter((f) => {
      const usualValue = usual.settings[f.key] ?? defaultSetting(f.default);
      return (form.settings[f.key] ?? usualValue) !== usualValue;
    }).length;
}
