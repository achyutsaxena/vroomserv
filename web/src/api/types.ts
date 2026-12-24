// Shapes from docs/api.md. Keep the two in step. Optional fields arrive as null.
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
}

export interface Car {
  id: string;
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
  /** Asked to get ready while Vroom Helper was off; it happens by itself when it connects. */
  waitingForHelper: boolean;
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

export interface EventCar {
  carId: string;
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
  connected: boolean;
  paired: boolean;
  carCount: number;
  trackCount: number;
  catalogueUpdatedAt?: string | null;
  raceServerReady: boolean;
}

export interface Activity {
  at: string;
  text: string;
}
