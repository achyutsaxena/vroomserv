// Made-up data for the mock API. Pictures are served from design/assets by path, never copied.
import type {
  Car, EventInput, EventSummary, RaceStatus, SettingGroup, Track, User,
} from '../src/api/types.ts';

const asset = (file: string) => `/mock-assets/${file}`;
const MB = 1024 * 1024;

/** id, name, picture, skins, MB, original, owners, version. The user ids are those in makeState. */
const sampleCars: [string, string, string, number, number, boolean, number[], string][] = [
  ['fsr_bmw_330i_btcc', 'BMW 330i M Sport BTCC', 'car_fsr_bmw_330i_btcc.jpg', 10, 465, false, [3], 'v1'],
  ['porsche_992_gt3_r_2023', 'Porsche 992 GT3 R 2023', 'car_porsche_992_gt3_r_2023.jpg', 17, 563, false, [1], 'alex1'],
  ['porsche_992_gt3_r_2023', 'Porsche 992 GT3 R 2023', 'car_porsche_992_gt3_r_2023.jpg', 21, 571, false, [2], 'sam1'],
  ['fw_elantra_tcr_2024', 'Hyundai Elantra N TCR', 'car_fw_elantra_tcr_2024.jpg', 19, 619, false, [2], 'v1'],
  ['ks_ferrari_296_gt3_2023', 'Ferrari 296 GT3 2023', 'car_ks_ferrari_296_gt3_2023.jpg', 10, 512, false, [1], 'v1'],
  ['fw_cupra_tcr_2024', 'Cupra Leon 2024', 'car_fw_cupra_tcr_2024.jpg', 40, 1741, false, [2], 'v1'],
  ['tatuusfa1', 'Tatuus FA01', 'car_tatuusfa1.jpg', 5, 84, true, [1, 2], 'v1'],
  ['vrc_erc_1998_auriel_csp', 'VRC ERC Auriel 4', 'car_vrc_erc_1998_auriel_csp.jpg', 8, 966, false, [1, 2], 'v1'],
  ['vrc_erc_1997_beamer_csp', 'VRC ERC Beamer 320', 'car_vrc_erc_1997_beamer_csp.jpg', 8, 697, false, [1], 'v1'],
  ['ferrari_laferrari', 'Ferrari LaFerrari', 'car_ferrari_laferrari.jpg', 7, 120, true, [1], 'v1'],
  ['ks_bmw_m4_akrapovic', 'BMW M4 Akrapovic', 'car_ks_bmw_m4_akrapovic.jpg', 6, 140, true, [2], 'v1'],
];

/** Which of the three share the i-th made-up car or track. */
const sharers = (i: number) => [1, ...(i % 2 ? [] : [2]), ...(i % 6 ? [] : [3])];

export function makeCars(): Car[] {
  const cars: Car[] = sampleCars.map(([id, name, file, skinCount, size, original, owners, version]) => ({
    id, version, owners, name, original, skinCount, sizeBytes: size * MB, thumbUrl: asset(file), brand: name.split(' ')[0],
  }));
  const makes = ['Aster', 'Brunel', 'Corvo', 'Dynamo', 'Estrel', 'Falke', 'Galena', 'Harrier'];
  const models = ['GT', 'Touring', 'Rally', 'Sprint', 'Cup', 'Endurance'];
  for (let i = cars.length; i < 321; i++) {
    const broken = i % 107 === 0;
    cars.push({
      id: `mock_car_${i}`,
      version: 'v1',
      owners: sharers(i),
      name: `${makes[i % makes.length]} ${models[i % models.length]} ${100 + i}`,
      brand: makes[i % makes.length],
      original: i % 9 === 0,
      problem: broken ? 'It has no data.acd file.' : null,
      sizeBytes: (40 + (i % 50)) * MB,
      thumbUrl: asset(sampleCars[i % sampleCars.length]![2]),
      skinCount: 1 + (i % 12),
    });
  }
  return cars;
}

const picture = (key: string) => ({
  previewUrl: asset(`track_${key}_preview.png`),
  outlineUrl: asset(`track_${key}_outline.png`),
});

export function makeTracks(): Track[] {
  const owners: Record<string, number[]> = {
    road_atlanta2018: [2], ks_nordschleife: [1, 2], vir: [1, 2], spa: [1], bilsterberg: [3], ks_silverstone: [1, 2, 3],
  };
  const real: [string, string, string, [string, string, number][], boolean][] = [
    ['road_atlanta2018', 'Road Atlanta', 'road_atlanta2018', [['grandprix', 'Grand Prix', 30]], false],
    ['ks_nordschleife', 'Nordschleife', 'ks_nordschleife', [['endurance', 'Endurance', 24], ['nordschleife', 'Tourist', 16]], true],
    ['vir', 'VIR', 'vir', [['full', 'Full Course', 32]], false],
    ['spa', 'Spa', 'spa', [['', 'Spa', 40]], true],
    ['bilsterberg', 'Bilster Berg', 'bilsterberg', [['bilsterberg', 'Bilster Berg', 18]], false],
    ['ks_silverstone', 'Silverstone', 'ks_silverstone', [['gp', 'GP', 32], ['national', 'National', 24]], true],
  ];
  const tracks: Track[] = real.map(([id, name, key, layouts, original]) => ({
    id, version: 'v1', owners: owners[id]!, name, original, sizeBytes: id === 'road_atlanta2018' ? 1126 * MB : 380 * MB,
    layouts: layouts.map(([layoutId, layoutName, pitboxes]) => ({
      id: layoutId, name: layoutName === name ? '' : layoutName, pitboxes, ...picture(key),
    })),
  }));
  tracks.push({ id: 'mock_track_broken', version: 'v1', owners: [1], name: 'Mock Unfinished Circuit', original: false, sizeBytes: 50 * MB, layouts: [] });
  for (let i = tracks.length; i < 75; i++) {
    tracks.push({
      id: `mock_track_${i}`,
      version: 'v1',
      owners: sharers(i),
      name: `Mock Circuit ${i}`,
      original: false,
      sizeBytes: (90 + i) * MB,
      layouts: [{ id: '', name: '', pitboxes: 20 }],
    });
  }
  return tracks;
}

export const usualInput = (): EventInput => ({
  name: '',
  trackId: '',
  layoutId: '',
  cars: [],
  sessions: {
    booking: { enabled: false, minutes: 10 },
    practice: { enabled: true, minutes: 10, open: true },
    qualify: { enabled: true, minutes: 10, open: true },
    race: { enabled: true, mode: 'laps', laps: 15, minutes: 20, waitSeconds: 60, open: true },
  },
  timeOfDay: '14:00',
  weathers: [{
    graphics: '3_clear', cspType: null, ambient: 22, road: 6, ambientVariation: 1, roadVariation: 1,
    windMin: 0, windMax: 0, windDirection: 0, windDirectionVariation: 0,
  }],
  csp: { required: true, minVersion: 2000 },
  settings: {
    'SERVER.ABS_ALLOWED': '1',
    'SERVER.TC_ALLOWED': '1',
    'SERVER.DAMAGE_MULTIPLIER': '0',
    'SERVER.FUEL_RATE': '100',
    'SERVER.FORCE_VIRTUAL_MIRROR': '1',
    'SERVER.PASSWORD': '',
  },
});

export const schema: SettingGroup[] = [
  {
    title: 'Assists',
    fields: [
      { key: 'SERVER.ABS_ALLOWED', label: 'ABS', type: 'select', default: '1', options: [{ value: '0', label: 'Off' }, { value: '1', label: 'Factory' }, { value: '2', label: 'Forced on' }] },
      { key: 'SERVER.TC_ALLOWED', label: 'Traction control', type: 'select', default: '1', options: [{ value: '0', label: 'Off' }, { value: '1', label: 'Factory' }, { value: '2', label: 'Forced on' }] },
      { key: 'SERVER.FORCE_VIRTUAL_MIRROR', label: 'Always show the virtual mirror', type: 'toggle', default: '1' },
    ],
  },
  {
    title: 'Realism',
    fields: [
      { key: 'SERVER.DAMAGE_MULTIPLIER', label: 'Damage', type: 'number', min: 0, max: 100, unit: '%', default: '0' },
      { key: 'SERVER.FUEL_RATE', label: 'Fuel use', type: 'number', min: 0, max: 500, unit: '%', default: '100' },
    ],
  },
  {
    title: 'Server',
    fields: [{ key: 'SERVER.PASSWORD', label: 'Join password', type: 'secret', help: 'Leave empty for no password.', default: '' }],
  },
];

export interface MockEvent {
  summary: EventSummary;
  input: EventInput;
  ownerId: number | null;
  /** Who changed an outdated mod. */
  changedBy?: number;
}

export interface MockPc {
  connected: boolean;
  updateNeeded: boolean;
  filesLeft: number;
  updatedAt: string;
}

export interface MockUser extends User {
  password: string;
  mustChange: boolean;
}

export interface MockState {
  users: MockUser[];
  cars: Car[];
  tracks: Track[];
  events: MockEvent[];
  race: RaceStatus;
  /** The paired PC of each user that has one. */
  pcs: Record<number, MockPc>;
  failDownloads: boolean;
  /** Pictures answer 404 until this time, as while the helper is still uploading them. */
  picturesFrom: number;
  activity: { at: string; text: string }[];
}

export const stoppedRace = (): RaceStatus => ({
  state: 'stopped', drivers: [], driverCount: 0, slots: 0, hasPassword: false, updatedAt: new Date().toISOString(),
});

export function summarise(state: Pick<MockState, 'cars' | 'tracks'>, id: number, input: EventInput, rest: Partial<EventSummary>): EventSummary {
  const track = state.tracks.find((t) => t.id === input.trackId);
  const layout = track?.layouts.find((l) => l.id === input.layoutId);
  const size = input.cars.reduce((sum, c) => {
    const car = state.cars.find((x) => x.id === c.carId);
    return sum + (car && !car.original ? car.sizeBytes : 0);
  }, track && !track.original ? track.sizeBytes : 0);
  return {
    id,
    name: input.name,
    state: 'draft',
    running: false,
    problem: null,
    note: null,
    waitingForFiles: false,
    outdated: [],
    different: [],
    trackId: input.trackId,
    layoutId: input.layoutId,
    trackName: track?.name ?? input.trackId,
    layoutName: layout?.name || null,
    previewUrl: layout?.previewUrl ?? null,
    carCount: input.cars.length,
    slots: input.cars.reduce((sum, c) => sum + c.count, 0),
    imported: false,
    ownerName: null,
    canEdit: true,
    downloadBytes: size,
    ...rest,
  };
}

export function makeState(): MockState {
  const user = (id: number, username: string, rest: Partial<MockUser> = {}): MockUser => ({
    id, username, role: 'driver', online: true, temporaryPasswordPending: false, password: 'password123', mustChange: false, ...rest,
  });
  const users: MockUser[] = [
    user(1, 'Alex', { role: 'admin' }),
    user(2, 'Sam'),
    user(3, 'Jordan', { online: false, lastSeen: new Date(Date.now() - 86_400_000).toISOString() }),
    user(4, 'Riley', { online: false, temporaryPasswordPending: true, password: 'temporary1', mustChange: true }),
    user(5, 'Casey'),
  ];
  const cars = makeCars();
  const tracks = makeTracks();
  const base = { cars, tracks };
  const versionOf = (carId: string) => cars.find((c) => c.id === carId)!.version;

  const make = (
    id: number, name: string, trackId: string, layoutId: string, picks: [string, number, string?][],
    rest: Partial<EventSummary>, ownerId: number | null, changedBy?: number,
  ): MockEvent => {
    const input: EventInput = {
      ...usualInput(), name, trackId, trackVersion: 'v1', layoutId,
      cars: picks.map(([carId, count, version]) => ({ carId, version: version ?? versionOf(carId), count, skins: [] })),
    };
    const imported = ownerId === null;
    const ownerName = users.find((u) => u.id === ownerId)?.username ?? null;
    return { input, ownerId, changedBy, summary: summarise(base, id, input, { imported, ownerName, ...rest }) };
  };

  const events: MockEvent[] = [
    make(1, 'Super Touring Night', 'road_atlanta2018', 'grandprix', [['vrc_erc_1998_auriel_csp', 4], ['fsr_bmw_330i_btcc', 4]], { state: 'ready', running: true }, 1),
    make(2, 'Spa GT3 Sunday', 'spa', '', [['porsche_992_gt3_r_2023', 10, 'gone'], ['ks_ferrari_296_gt3_2023', 10]], { state: 'ready' }, 1, 2),
    make(3, 'VIR Touring', 'vir', 'full', [['porsche_992_gt3_r_2023', 8, 'sam1'], ['tatuusfa1', 8]], { state: 'ready' }, 2),
    make(4, 'Nordschleife GT3', 'ks_nordschleife', 'endurance', [['ks_ferrari_296_gt3_2023', 24]], { state: 'ready' }, null),
    make(5, 'Bilster Berg TCR', 'bilsterberg', 'bilsterberg', [['fw_elantra_tcr_2024', 6], ['fw_cupra_tcr_2024', 5]], { state: 'ready' }, null),
    make(6, 'Silverstone F4', 'ks_silverstone', 'gp', [['tatuusfa1', 8]], { state: 'ready' }, null),
    make(7, 'Sunday Sprint', 'ks_silverstone', 'national', [['fw_elantra_tcr_2024', 6]], { waitingForFiles: true }, 2),
  ];

  const at = (hour: number, minute: number) => {
    const d = new Date();
    d.setHours(hour, minute, 0, 0);
    return d.toISOString();
  };
  const pc = (connected: boolean): MockPc => ({ connected, updateNeeded: false, filesLeft: 0, updatedAt: at(19, 40) });

  const state: MockState = {
    users,
    cars,
    tracks,
    events,
    race: stoppedRace(),
    failDownloads: false,
    picturesFrom: 0,
    pcs: { 1: pc(true), 2: pc(true), 3: pc(false) },
    activity: [
      { at: at(20, 14), text: 'Alex started Super Touring Night' },
      { at: at(20, 2), text: 'Sam connected Vroom Helper' },
      { at: at(19, 55), text: 'Sam created VIR Touring' },
      { at: at(19, 40), text: 'Alex connected Vroom Helper' },
    ],
  };
  state.race = runningRace(state, events[0]!, 3, 'qualify', 402);
  return state;
}

export function runningRace(
  state: Pick<MockState, 'cars' | 'tracks'>, event: MockEvent, drivers: number,
  session: RaceStatus['session'], secondsLeft: number,
): RaceStatus {
  const track = state.tracks.find((t) => t.id === event.input.trackId);
  return {
    state: 'running',
    event: event.summary,
    cars: event.input.cars.flatMap((c) => {
      const car = state.cars.find((x) => x.id === c.carId);
      return car ? [{ id: car.id, name: car.name, thumbUrl: car.thumbUrl, sizeBytes: car.sizeBytes, original: car.original }] : [];
    }),
    track: track ? { id: track.id, name: track.name, previewUrl: event.summary.previewUrl, sizeBytes: track.sizeBytes, original: track.original } : null,
    drivers: Array.from({ length: drivers }, (_, i) => ({ name: `Driver ${i + 1}`, car: event.input.cars[0]?.carId ?? '' })),
    driverCount: drivers,
    slots: event.summary.slots,
    session,
    // The real server has no clock while nobody is connected.
    secondsLeft: drivers > 0 ? secondsLeft : null,
    raceLength: event.input.sessions.race.mode === 'laps' ? `${event.input.sessions.race.laps} laps` : `${event.input.sessions.race.minutes} min`,
    joinUrl: 'acmanager://race/online/join?ip=mock.local&httpPort=8081',
    joinAddress: 'mock.local:9600',
    hasPassword: false,
    updatedAt: new Date().toISOString(),
  };
}
