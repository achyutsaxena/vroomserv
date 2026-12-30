// Shapes from docs/api.md. Keep the two in step. Optional fields arrive as null.
export type ColourName =
  | 'background' | 'topBar' | 'panel' | 'raised' | 'line' | 'accent' | 'highlight' | 'heading'
  | 'mainButtonText' | 'text' | 'quietText' | 'online' | 'error' | 'stopButton' | 'stopButtonText';
export type Colours = Partial<Record<ColourName, string>>;
export type Part = 'logo' | 'background' | 'icon';

/** A group's own look. Only what was set is there. */
export interface Branding {
  name?: string | null;
  logo?: string | null;
  background?: string | null;
  icon?: string | null;
  colours: Colours;
}

export interface Me {
  id: number;
  username: string;
  role: 'admin' | 'driver';
  mustChangePassword: boolean;
}

export interface User {
  id: number;
  username: string;
  role: 'admin' | 'driver';
  online: boolean;
  lastSeen?: string | null;
  temporaryPasswordPending: boolean;
  /** Null when this user has no paired PC. */
  sharing?: { connected: boolean; carCount: number; trackCount: number } | null;
}

/** Someone with a library. */
export interface Person {
  userId: number;
  username: string;
  connected: boolean;
  carCount: number;
  trackCount: number;
}

export interface Car {
  id: string;
  /** Hash of the race files. The same id with another version is another entry. Empty when not known. */
  version: string;
  owners: number[];
  name: string;
  brand?: string | null;
  original: boolean;
  problem?: string | null;
  sizeBytes: number;
  thumbUrl?: string | null;
  skinCount: number;
}

export interface Layout {
  id: string;
  name: string;
  pitboxes?: number | null;
  length?: string | null;
  previewUrl?: string | null;
  outlineUrl?: string | null;
}

export interface Track {
  id: string;
  version: string;
  owners: number[];
  name: string;
  original: boolean;
  sizeBytes: number;
  layouts: Layout[];
}

export interface Catalogue {
  updatedAt?: string | null;
  cars: Car[];
  tracks: Track[];
}

export interface Skin {
  id: string;
  name: string;
  thumbUrl?: string | null;
}

export interface EventSummary {
  id: number;
  name: string;
  state: 'draft' | 'preparing' | 'ready';
  running: boolean;
  problem?: string | null;
  /** The race files are still being uploaded for the first time; it gets ready by itself. */
  waitingForFiles: boolean;
  /** Mods in the event's version that nobody has any more. */
  outdated: Outdated[];
  /** Mods the signed-in user has in another version than the event. */
  different: Different[];
  note?: string | null;
  trackId: string;
  layoutId: string;
  trackName: string;
  layoutName?: string | null;
  previewUrl?: string | null;
  carCount: number;
  slots: number;
  imported: boolean;
  ownerName?: string | null;
  canEdit: boolean;
  downloadBytes: number;
}

export type ModKind = 'car' | 'track';

export interface Outdated {
  kind: ModKind;
  id: string;
  name: string;
  /** The user whose library had that version and now has another. */
  changedBy?: number | null;
  hasNew: boolean;
}

export interface Different {
  kind: ModKind;
  id: string;
  name: string;
  version: string;
}

export interface EventCar {
  carId: string;
  /** Null or missing matches every version; the server fills one in when the event is saved. */
  version?: string | null;
  count: number;
  /** skins[i] is for the i-th car. An empty or missing entry means automatic. */
  skins: string[];
}

export interface Weather {
  graphics: string;
  cspType: number | null;
  ambient: number;
  road: number;
  ambientVariation: number;
  roadVariation: number;
  windMin: number;
  windMax: number;
  windDirection: number;
  windDirectionVariation: number;
}

export interface EventInput {
  name: string;
  trackId: string;
  trackVersion?: string | null;
  layoutId: string;
  cars: EventCar[];
  sessions: {
    booking: { enabled: boolean; minutes: number };
    practice: { enabled: boolean; minutes: number; open: boolean };
    qualify: { enabled: boolean; minutes: number; open: boolean };
    race: {
      enabled: boolean;
      mode: 'laps' | 'time';
      laps: number;
      minutes: number;
      waitSeconds: number;
      open: boolean;
    };
  };
  timeOfDay: string;
  weathers: Weather[];
  csp: { required: boolean; minVersion: number };
  settings: Record<string, string>;
}

export interface EventDetail extends EventSummary {
  input: EventInput;
  carNames: Record<string, string>;
}

export interface SettingField {
  key: string;
  label: string;
  help?: string | null;
  type: 'number' | 'toggle' | 'select' | 'text' | 'secret';
  min?: number | null;
  max?: number | null;
  step?: number | null;
  unit?: string | null;
  options?: { value: string; label: string }[] | null;
  default?: string | number | boolean | null;
}

export interface SettingGroup {
  title: string;
  fields: SettingField[];
}

export interface RaceItem {
  id: string;
  name: string;
  sizeBytes?: number | null;
  original: boolean;
}

export interface RaceStatus {
  state: 'stopped' | 'starting' | 'running' | 'crashed';
  event?: EventSummary | null;
  cars?: (RaceItem & { thumbUrl?: string | null })[] | null;
  track?: (RaceItem & { previewUrl?: string | null }) | null;
  drivers: { name: string; car: string }[];
  driverCount: number;
  slots: number;
  session?: 'booking' | 'practice' | 'qualify' | 'race' | null;
  secondsLeft?: number | null;
  raceLength?: string | null;
  joinUrl?: string | null;
  joinAddress?: string | null;
  hasPassword: boolean;
  message?: string | null;
  updatedAt: string;
}

export interface HelperStatus {
  paired: boolean;
  connected: boolean;
  /** An old Vroom Helper tried to connect. */
  updateNeeded: boolean;
  carCount: number;
  trackCount: number;
  /** Race files still to arrive. */
  filesLeft: number;
  catalogueUpdatedAt?: string | null;
}

export interface PlanItem {
  kind: ModKind;
  id: string;
  version: string;
  name: string;
  sizeBytes: number;
}

export interface PlanPart {
  userId: number;
  username: string;
  online: boolean;
  items: PlanItem[];
  sizeBytes: number;
}

export interface DownloadPlan {
  parts: PlanPart[];
  have: PlanItem[];
  missing: PlanItem[];
  original: PlanItem[];
}

export interface Activity {
  at: string;
  text: string;
}
