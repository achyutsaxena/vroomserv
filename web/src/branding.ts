// The build's own name and pictures; the server's come first. A build can replace this file with a group's own: set
// VROOMSERV_BRANDING to a folder holding a branding.ts that exports the same `branding`.
export interface Branding {
  /** The page title, and the logo's text. */
  name: string;
  /** Without one the name is written where the logo goes. */
  logo?: string;
  /** The tab icon. Without one it is a chequered flag in the look's colours. */
  favicon?: string;
  /** Behind the sign-in form, and in place of missing pictures. Without one they are striped. */
  background?: string;
}

export const branding: Branding = {
  name: 'vroomserv',
};
