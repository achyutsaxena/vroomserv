import { branding } from '@branding';

/** The logo to show: one the owner put on the server, otherwise the build's own, if it has one. */
export let logo = branding.logo;

/** Asked once, before anything is drawn. */
export async function loadLogo() {
  try {
    const reply = await fetch('/api/branding');
    if (reply.ok && ((await reply.json()) as { logo: boolean }).logo) logo = '/branding/logo';
  } catch {
    // The build's own look will do; signing in reports a server that cannot be reached.
  }
}
