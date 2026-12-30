import { request } from './client.ts';
import type {
  Activity, Branding, Catalogue, DownloadPlan, EventDetail, EventInput, EventSummary, HelperStatus, Me, Person,
  RaceStatus, SettingGroup, Skin, User,
} from './types.ts';

const id = (value: string | number) => encodeURIComponent(value);
const prepareQuery = (prepare: boolean) => (prepare ? '?prepare=true' : '');

export const api = {
  branding: () => request<Branding>('GET', '/api/branding'),
  saveBranding: (form: FormData) => request<Branding>('PUT', '/api/branding', form),
  /** Checks brandfiles and changes nothing; the logo comes as a `data:` address. */
  checkBrandfiles: (zip: Blob) =>
    request<{ name?: string | null; logo?: string | null }>('POST', '/api/branding/brandfiles?check=true', zip),
  loadBrandfiles: (zip: Blob) => request<Branding>('POST', '/api/branding/brandfiles', zip),

  me: () => request<Me>('GET', '/api/auth/me'),
  login: (username: string, password: string) => request<Me>('POST', '/api/auth/login', { username, password }),
  logout: () => request<void>('POST', '/api/auth/logout'),
  changePassword: (currentPassword: string, newPassword: string) =>
    request<Me>('POST', '/api/auth/change-password', { currentPassword, newPassword }),

  users: () => request<User[]>('GET', '/api/users'),
  addUser: (username: string) =>
    request<{ user: User; temporaryPassword: string }>('POST', '/api/users', { username }),
  resetPassword: (userId: number) =>
    request<{ temporaryPassword: string }>('POST', `/api/users/${id(userId)}/reset-password`),
  removeUser: (userId: number) => request<void>('DELETE', `/api/users/${id(userId)}`),

  catalogue: () => request<Catalogue>('GET', '/api/catalogue'),
  skins: (carId: string, version?: string | null) =>
    request<Skin[]>('GET', `/api/catalogue/cars/${id(carId)}/skins${version ? `?version=${id(version)}` : ''}`),

  events: () => request<EventSummary[]>('GET', '/api/events'),
  event: (eventId: number) => request<EventDetail>('GET', `/api/events/${id(eventId)}`),
  newEvent: () => request<EventInput>('GET', '/api/events/new'),
  /** With `prepare` the event gets ready in the background straight away; without it it is a draft. */
  createEvent: (input: EventInput, prepare: boolean) =>
    request<EventDetail>('POST', `/api/events${prepareQuery(prepare)}`, input),
  updateEvent: (eventId: number, input: EventInput, prepare: boolean) =>
    request<EventDetail>('PUT', `/api/events/${id(eventId)}${prepareQuery(prepare)}`, input),
  deleteEvent: (eventId: number) => request<void>('DELETE', `/api/events/${id(eventId)}`),
  duplicateEvent: (eventId: number) => request<EventDetail>('POST', `/api/events/${id(eventId)}/duplicate`),
  getReady: (eventId: number) => request<void>('POST', `/api/events/${id(eventId)}/get-ready`),
  startEvent: (eventId: number, confirm: boolean) =>
    request<RaceStatus>('POST', `/api/events/${id(eventId)}/start`, { confirm }),
  useNewVersions: (eventId: number) => request<EventDetail>('POST', `/api/events/${id(eventId)}/use-new-versions`),
  downloadPlan: (eventId: number) => request<DownloadPlan>('GET', `/api/events/${id(eventId)}/downloads`),
  settingsSchema: () => request<SettingGroup[]>('GET', '/api/settings/schema'),

  race: () => request<RaceStatus>('GET', '/api/race'),
  stopRace: (confirm: boolean) => request<RaceStatus>('POST', '/api/race/stop', { confirm }),

  activity: () => request<Activity[]>('GET', '/api/activity?limit=50'),
  helperStatus: () => request<HelperStatus>('GET', '/api/helper/status'),
  pairingCode: () => request<{ code: string; expiresAt: string }>('POST', '/api/helper/pairing-code'),
  disconnectHelper: () => request<void>('POST', '/api/helper/disconnect'),
  disconnectUser: (userId: number) => request<void>('POST', `/api/helper/disconnect/${id(userId)}`),
  people: () => request<Person[]>('GET', '/api/helper/people'),
  raceServer: () => request<{ ready: boolean }>('GET', '/api/race-server'),
};
