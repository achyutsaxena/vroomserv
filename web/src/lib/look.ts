// The pure parts of the look: which value wins, the colours, and the unsaved changes of Admin > Branding.
import type { Branding as Build } from '../branding.ts';
import type { Branding, ColourName, Colours, Part } from '../api/types.ts';

export const PARTS: readonly Part[] = ['logo', 'background', 'icon'];

/** The contract's name, the variable in styles.css and the label, in the order of the screen. */
export const COLOURS: readonly (readonly [ColourName, string, string])[] = [
  ['background', '--bg', 'Background'],
  ['topBar', '--bar', 'Top bar'],
  ['panel', '--panel', 'Panels'],
  ['raised', '--raise', 'Raised parts'],
  ['line', '--line', 'Lines'],
  ['accent', '--green', 'Accent'],
  ['highlight', '--tan', 'Highlight'],
  ['heading', '--cream', 'Headings, main button'],
  ['mainButtonText', '--cream-ink', 'Main button text'],
  ['text', '--text', 'Text'],
  ['quietText', '--dim', 'Quiet text'],
  ['online', '--online', 'Online'],
  ['error', '--red', 'Remove, errors'],
  ['stopButton', '--stop-bg', 'Stop button'],
  ['stopButtonText', '--stop-ink', 'Stop button text'],
];

export type AllColours = Record<ColourName, string>;

export interface Look {
  name: string;
  logo?: string;
  background?: string;
  /** Without one the tab icon is the flag. */
  icon?: string;
}

/** The server's value, then the build's own. The default look is the build that has nothing of its own. */
export function lookOf(server: Branding, build: Build): Look {
  return {
    name: server.name || build.name,
    logo: server.logo || build.logo,
    background: server.background || build.background,
    icon: server.icon || build.favicon,
  };
}

/** "#abc" or "abcdef" as "#rrggbb"; null when it is not a hex colour. */
export function normaliseHex(text: string): string | null {
  const hex = /^#?([0-9a-f]{3}|[0-9a-f]{6})$/i.exec(text.trim())?.[1]?.toLowerCase();
  if (!hex) return null;
  return `#${hex.length === 3 ? hex.replace(/./g, '$&$&') : hex}`;
}

/** White on the accent, unless that is too faint to read. */
export function textOnAccent(accent: string): '#fff' | '#000' {
  const [r, g, b] = [1, 3, 5].map((i) => {
    const c = parseInt(accent.slice(i, i + 2), 16) / 255;
    return c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4;
  }) as [number, number, number];
  const contrast = 1.05 / (0.2126 * r + 0.7152 * g + 0.0722 * b + 0.05);
  return contrast < 3 ? '#000' : '#fff';
}

/** Every colour variable, for a part of the page that shows its own colours. */
export function variables(colours: AllColours): Record<string, string> {
  return {
    ...Object.fromEntries(COLOURS.map(([name, variable]) => [variable, colours[name]])),
    '--on-accent': textOnAccent(colours.accent),
  };
}

/** The chequered flag of Vroom Helper's icon, the default tab icon. */
export function flagIcon({ panel, heading, accent }: AllColours): string {
  const svg =
    `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 32 32"><rect width="32" height="32" rx="6" fill="${panel}"/>` +
    `<g transform="translate(6.5 8) skewX(-12)" fill="${heading}"><path d="M0 0h21v16H0z"/>` +
    `<path fill="${accent}" d="M5.25 0h5.25v5.33H5.25zM15.75 0H21v5.33h-5.25zM0 5.33h5.25v5.34H0zM10.5 5.33h5.25v5.34H10.5zM5.25 10.67h5.25V16H5.25zM15.75 10.67H21V16h-5.25z"/></g></svg>`;
  return `data:image/svg+xml,${encodeURIComponent(svg)}`;
}

/** What Admin > Branding holds before "Save changes". */
export interface Draft {
  name: string;
  /** Only the colours that are set. */
  colours: Colours;
  /** A new file, or null to go back to the default. Left out, the picture stays. */
  pictures: Partial<Record<Part, File | null>>;
}

export const draftOf = (saved: Branding): Draft => ({ name: saved.name ?? '', colours: { ...saved.colours }, pictures: {} });

export function hasChanges(draft: Draft, saved: Branding): boolean {
  return (
    draft.name.trim() !== (saved.name ?? '') ||
    COLOURS.some(([name]) => draft.colours[name] !== saved.colours[name]) ||
    PARTS.some((part) => draft.pictures[part] !== undefined)
  );
}

/** The form data of PUT /api/branding. */
export function changeBody({ name, colours, pictures }: Draft): FormData {
  const form = new FormData();
  const reset = PARTS.filter((part) => pictures[part] === null);
  form.append('branding', JSON.stringify({ name: name.trim() || undefined, colours, reset }));
  for (const part of PARTS) {
    const file = pictures[part];
    if (file) form.append(part, file);
  }
  return form;
}
