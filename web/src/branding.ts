// The name and pictures of the app. A build can replace this file with a group's own: set
// VROOMSERV_BRANDING to a folder holding a branding.ts that exports the same `branding`.
export interface Branding {
  /** The page title, and the logo's text. */
  name: string;
  /** Without one the name is written where the logo goes. */
  logo?: string;
  favicon: string;
  /** Behind the sign-in form, and in place of missing pictures. Without one they are striped. */
  background?: string;
}

/** The chequered flag of Vroom Helper's icon. */
const flag =
  '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 32 32"><rect width="32" height="32" rx="6" fill="#0a2219"/>' +
  '<g transform="translate(6.5 8) skewX(-12)" fill="#efe6d0"><path d="M0 0h21v16H0z"/>' +
  '<path fill="#2f9460" d="M5.25 0h5.25v5.33H5.25zM15.75 0H21v5.33h-5.25zM0 5.33h5.25v5.34H0zM10.5 5.33h5.25v5.34H10.5zM5.25 10.67h5.25V16H5.25zM15.75 10.67H21V16h-5.25z"/></g></svg>';

export const branding: Branding = {
  name: 'vroomserv',
  favicon: `data:image/svg+xml,${encodeURIComponent(flag)}`,
};
