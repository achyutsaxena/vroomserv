// The look in use: the server's own, over the build's. Applied to the page and followed by the screens.
import { useSyncExternalStore } from 'react';
import { branding } from '@branding';
import { api } from './api/index.ts';
import type { Branding } from './api/types.ts';
import { COLOURS, flagIcon, lookOf, normaliseHex, textOnAccent, type AllColours, type Look } from './lib/look.ts';

/** The colours of styles.css, read before anything overrides them. */
export let defaultColours: AllColours;
let saved: Branding = { colours: {} };
let look: Look = lookOf(saved, branding);
const listeners = new Set<() => void>();

function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => void listeners.delete(listener);
}

export const useLook = () => useSyncExternalStore(subscribe, () => look);
/** What the server has set. */
export const useSaved = () => useSyncExternalStore(subscribe, () => saved);

export function showLook(server: Branding) {
  saved = server;
  look = lookOf(server, branding);
  const colours = { ...defaultColours, ...server.colours };
  const { style } = document.documentElement;
  for (const [name, variable] of COLOURS) {
    if (server.colours[name]) style.setProperty(variable, colours[name]);
    else style.removeProperty(variable);
  }
  style.setProperty('--on-accent', textOnAccent(colours.accent));
  document.title = look.name;
  document.querySelector<HTMLLinkElement>('link[rel=icon]')!.href = look.icon ?? flagIcon(colours);
  document.querySelector<HTMLMetaElement>('meta[name=theme-color]')!.content = colours.topBar;
  listeners.forEach((listener) => listener());
}

/** Asked once, before anything is drawn. */
export async function loadLook() {
  const styles = getComputedStyle(document.documentElement);
  defaultColours = Object.fromEntries(
    COLOURS.map(([name, variable]) => [name, normaliseHex(styles.getPropertyValue(variable))!]),
  ) as AllColours;
  try {
    showLook(await api.branding());
  } catch {
    // The build's own look will do; signing in reports a server that cannot be reached.
    showLook(saved);
  }
}
