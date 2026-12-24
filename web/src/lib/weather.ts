import type { Weather } from '../api/types.ts';

export interface WeatherChoice {
  value: string;
  label: string;
  graphics: string;
  cspType: number | null;
}

const standard: [string, string][] = [
  ['3_clear', 'Clear'],
  ['4_mid_clear', 'Mostly clear'],
  ['5_light_clouds', 'Light clouds'],
  ['6_mid_clouds', 'Cloudy'],
  ['7_heavy_clouds', 'Heavy clouds'],
  ['2_light_fog', 'Light fog'],
  ['1_heavy_fog', 'Heavy fog'],
];

// Custom Shaders Patch weather types, in the order of their numbers.
const cspNames = [
  'light thunderstorm', 'thunderstorm', 'heavy thunderstorm', 'light drizzle', 'drizzle', 'heavy drizzle',
  'light rain', 'rain', 'heavy rain', 'light snow', 'snow', 'heavy snow', 'light sleet', 'sleet',
  'heavy sleet', 'clear', 'few clouds', 'scattered clouds', 'broken clouds', 'overcast', 'fog', 'mist',
  'smoke', 'haze', 'sand', 'dust', 'squalls', 'tornado', 'hurricane', 'cold', 'hot', 'windy', 'hail',
];

const choiceValue = (graphics: string, cspType: number | null) => `${graphics}|${cspType ?? ''}`;

export const weatherChoices: WeatherChoice[] = [
  ...standard.map(([graphics, label]) => ({ value: choiceValue(graphics, null), label, graphics, cspType: null })),
  ...cspNames.map((name, cspType) => ({
    value: choiceValue('3_clear', cspType),
    label: `CSP ${name}`,
    graphics: '3_clear',
    cspType,
  })),
];

/** The choices, plus the event's own weather when it is not one of them (imported events). */
export function choicesFor(weather: Weather): { selected: string; choices: WeatherChoice[] } {
  const selected = choiceValue(weather.graphics, weather.cspType ?? null);
  if (weatherChoices.some((c) => c.value === selected)) return { selected, choices: weatherChoices };
  const known = weather.cspType == null ? undefined : cspNames[weather.cspType];
  const label = known ? `CSP ${known} (${weather.graphics})` : weather.graphics;
  const own = { value: selected, label, graphics: weather.graphics, cspType: weather.cspType ?? null };
  return { selected, choices: [own, ...weatherChoices] };
}

export const defaultWeather: Weather = {
  graphics: '3_clear',
  cspType: null,
  ambient: 22,
  road: 6,
  ambientVariation: 1,
  roadVariation: 1,
  windMin: 0,
  windMax: 0,
  windDirection: 0,
  windDirectionVariation: 0,
};
