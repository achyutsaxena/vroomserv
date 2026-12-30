// Dev only: answers docs/api.md from memory so the screens work without the server.
// POST /api/__mock {"do": "..."} switches between states; see `control` below.
import { createReadStream, existsSync } from 'node:fs';
import type { IncomingMessage, Server, ServerResponse } from 'node:http';
import { basename, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import type { Plugin } from 'vite';
import { WebSocketServer, type WebSocket } from 'ws';
import type { Branding, DownloadPlan, EventInput, Me, Part, PlanItem, PlanPart } from '../src/api/types.ts';
import {
  makeState, runningRace, schema, stoppedRace, summarise, usualInput,
  type MockEvent, type MockState, type MockUser,
} from './data.ts';

const assets = fileURLToPath(new URL('../../design/assets/', import.meta.url));
const RECORD = '\x1e';
const EMPTY_ZIP = 'PK\x05\x06' + '\0'.repeat(18);
const PARTS: Part[] = ['logo', 'background', 'icon'];

let state: MockState = makeState();
let nextId = 100;
/** The server's own look: nothing is set at first. */
let look: { name?: string; colours: Branding['colours']; pictures: Partial<Record<Part, { type: string; bytes: Buffer; version: number }>> } = {
  colours: {},
  pictures: {},
};
const sockets = new Set<WebSocket>();

function push(target: string, ...args: unknown[]) {
  const message = JSON.stringify({ type: 1, target, arguments: args }) + RECORD;
  sockets.forEach((s) => s.send(message));
}

const log = (text: string) => state.activity.unshift({ at: new Date().toISOString(), text });
const setRace = (race: MockState['race']) => {
  state.race = race;
  state.events.forEach((e) => (e.summary.running = race.state !== 'stopped' && e.summary.id === race.event?.id));
  push('raceChanged', race);
  push('eventsChanged');
};
const eventsChanged = () => push('eventsChanged');

class Fail {
  constructor(public status: number, public message: string, public code?: string, public extra: object = {}) {}
}

const me = (u: MockUser): Me => ({ id: u.id, username: u.username, role: u.role, mustChangePassword: u.mustChange });

/** Everyone's libraries together: only paired users count as owners. */
function catalogue() {
  const shared = <T extends { owners: number[] }>(list: T[]) =>
    list
      .map((entry) => ({ ...entry, owners: entry.owners.filter((id) => state.pcs[id]) }))
      .filter((entry) => entry.owners.length > 0);
  return { updatedAt: new Date().toISOString(), cars: shared(state.cars), tracks: shared(state.tracks) };
}

function counts(userId: number) {
  const { cars, tracks } = catalogue();
  return {
    carCount: cars.filter((c) => c.owners.includes(userId)).length,
    trackCount: tracks.filter((t) => t.owners.includes(userId)).length,
  };
}

const connected = (userId: number) => Boolean(state.pcs[userId]?.connected);
const anyOnline = (owners: number[]) => owners.some(connected);

function status(userId: number) {
  const pc = state.pcs[userId];
  return {
    paired: Boolean(pc),
    connected: Boolean(pc?.connected),
    updateNeeded: Boolean(pc?.updateNeeded),
    filesLeft: pc?.filesLeft ?? 0,
    catalogueUpdatedAt: pc?.updatedAt ?? null,
    ...counts(userId),
  };
}

const people = () =>
  state.users
    .filter((u) => state.pcs[u.id])
    .map((u) => ({ userId: u.id, username: u.username, connected: connected(u.id), ...counts(u.id) }));

const publicUser = ({ password: _password, mustChange: _mustChange, ...user }: MockUser) => ({
  ...user,
  sharing: state.pcs[user.id] ? { connected: connected(user.id), ...counts(user.id) } : null,
});

/** The track and cars of an event, with their catalogue entry when somebody has that version. */
function contents(input: EventInput) {
  const data = catalogue();
  const one = <T extends { id: string; version: string; owners: number[]; name: string; original: boolean; sizeBytes: number }>(
    kind: 'car' | 'track', list: T[], all: T[], id: string, version: string | null | undefined,
  ) => ({
    kind,
    id,
    version: version ?? '',
    entry: list.find((e) => e.id === id && (version == null || e.version === version)),
    others: list.filter((e) => e.id === id),
    known: all.find((e) => e.id === id && (version == null || e.version === version)) ?? all.find((e) => e.id === id),
  });
  return [
    one('track', data.tracks, state.tracks, input.trackId, input.trackVersion),
    ...input.cars.map((c) => one('car', data.cars, state.cars, c.carId, c.version)),
  ];
}

function plan(userId: number, input: EventInput): DownloadPlan {
  const result: DownloadPlan = { parts: [], have: [], missing: [], original: [] };
  let wanted: { item: PlanItem; owners: number[] }[] = [];
  for (const c of contents(input)) {
    const item = { kind: c.kind, id: c.id, version: c.version, name: c.known?.name ?? c.id, sizeBytes: c.known?.sizeBytes ?? 0 };
    if (c.known?.original) result.original.push(item);
    else if (!c.entry) result.missing.push(item);
    else if (c.entry.owners.includes(userId)) result.have.push(item);
    else wanted.push({ item, owners: c.entry.owners });
  }
  for (const online of [true, false]) {
    for (;;) {
      const best = state.users
        .filter((u) => connected(u.id) === online)
        .map((u) => ({ user: u, items: wanted.filter((w) => w.owners.includes(u.id)) }))
        .sort((a, b) => b.items.length - a.items.length)[0];
      if (!best?.items.length) break;
      const items = best.items.map((w) => w.item);
      const part: PlanPart = {
        userId: best.user.id, username: best.user.username, online, items,
        sizeBytes: items.reduce((sum, i) => sum + i.sizeBytes, 0),
      };
      result.parts.push(part);
      wanted = wanted.filter((w) => !best.items.includes(w));
    }
  }
  return result;
}

function canEdit(user: MockUser, e: MockEvent) {
  return user.role === 'admin' || e.ownerId === user.id;
}

function summaryFor(user: MockUser, e: MockEvent) {
  const items = contents(e.input);
  return {
    ...e.summary,
    canEdit: canEdit(user, e),
    outdated: items
      .filter((c) => c.version && !c.entry)
      .map((c) => ({ kind: c.kind, id: c.id, name: c.known?.name ?? c.id, changedBy: e.changedBy ?? null, hasNew: c.others.length > 0 })),
    different: items
      .filter((c) => c.entry && !c.entry.original && !c.entry.owners.includes(user.id) && c.others.some((o) => o.owners.includes(user.id)))
      .map((c) => ({ kind: c.kind, id: c.id, name: c.entry!.name, version: c.version })),
    downloadBytes: items.reduce((sum, c) => sum + (c.known && !c.known.original ? c.known.sizeBytes : 0), 0),
  };
}

function detail(user: MockUser, e: MockEvent) {
  const carNames = Object.fromEntries(e.input.cars.map((c) => [c.carId, state.cars.find((x) => x.id === c.carId)?.name ?? c.carId]));
  return { ...summaryFor(user, e), input: e.input, carNames };
}

function find(id: string | number) {
  const event = state.events.find((e) => e.summary.id === Number(id));
  if (!event) throw new Fail(404, 'That event no longer exists.');
  return event;
}

function temporaryPassword() {
  return `temp-${Math.random().toString(36).slice(2, 10)}`;
}

/** As the server does, a missing version is the owner's own, otherwise the first. */
function withVersions(input: EventInput, userId: number): EventInput {
  const pick = <T extends { id: string; version: string; owners: number[] }>(list: T[], id: string) =>
    (list.find((e) => e.id === id && e.owners.includes(userId)) ?? list.find((e) => e.id === id))?.version ?? null;
  return {
    ...input,
    trackVersion: input.trackVersion ?? pick(state.tracks, input.trackId),
    cars: input.cars.map((c) => ({ ...c, version: c.version ?? pick(state.cars, c.carId) })),
  };
}

const helperChanged = () => {
  push('helperChanged');
  push('catalogueChanged');
};

function control(body: Record<string, unknown>) {
  const userId = state.users.find((u) => u.username === String(body.user ?? 'Alex'))?.id ?? 1;
  switch (body.do) {
    case 'reset':
      state = makeState();
      look = { colours: {}, pictures: {} };
      break;
    // A PC pairs and sends its library.
    case 'connect':
      state.pcs[userId] = { connected: true, updateNeeded: false, filesLeft: 0, updatedAt: new Date().toISOString() };
      helperChanged();
      break;
    case 'helper': {
      const pc = state.pcs[userId];
      if (body.paired === false) delete state.pcs[userId];
      else {
        state.pcs[userId] = {
          updatedAt: pc?.updatedAt ?? new Date().toISOString(),
          connected: body.connected === true,
          updateNeeded: body.updateNeeded === true,
          filesLeft: Number(body.filesLeft ?? 0),
        };
      }
      helperChanged();
      break;
    }
    case 'race': {
      const event = state.events.find((e) => e.summary.id === 1)!;
      if (body.state === 'stopped') setRace(stoppedRace());
      else if (body.state === 'starting') setRace({ ...stoppedRace(), state: 'starting', event: event.summary });
      else if (body.state === 'crashed') setRace({ ...stoppedRace(), state: 'crashed', event: event.summary, message: 'The race server stopped: it could not read the track files.' });
      else setRace(runningRace(state, event, Number(body.drivers ?? 3), 'qualify', 402));
      break;
    }
    case 'delayPictures':
      state.picturesFrom = Date.now() + Number(body.ms ?? 12_000);
      break;
    case 'downloadFail':
      state.failDownloads = true;
      break;
    case 'events': {
      find(4).summary.state = 'preparing';
      Object.assign(find(5).summary, { state: 'draft', problem: 'The race files of Cupra Leon 2024 are not on the server.' });
      find(6).summary.note = 'Uses the GP layout.';
      eventsChanged();
      break;
    }
  }
}

const PREPARE_MS = 2500;
let queue: Promise<void> = Promise.resolve();

/** Gets an event ready in the background, one at a time. No helper is needed. */
function prepare(event: MockEvent) {
  Object.assign(event.summary, { problem: null, state: 'preparing', waitingForFiles: false });
  eventsChanged();
  queue = queue.then(
    () =>
      new Promise((done) =>
        setTimeout(() => {
          event.summary.state = 'ready';
          eventsChanged();
          done();
        }, PREPARE_MS),
      ),
  );
}

function sendZip(res: ServerResponse, owners: number[], name: string) {
  if (!owners.length) throw new Fail(404, 'Nobody shares that version.');
  if (!anyOnline(owners)) throw new Fail(503, 'Everyone who has it is offline.', 'helperOff');
  if (state.failDownloads) throw new Fail(502, 'Vroom Helper did not send the files.');
  res.setHeader('Content-Type', 'application/zip');
  res.setHeader('Content-Disposition', `attachment; filename="${name}.zip"`);
  res.end(EMPTY_ZIP);
}

const brandingView = (): Branding => ({
  name: look.name ?? null,
  colours: look.colours,
  ...Object.fromEntries(PARTS.map((p) => [p, look.pictures[p] ? `/branding/${p}?v=${look.pictures[p].version}` : null])),
});

/** The look a loaded zip gives here, whatever is in it. */
const sampleLook = {
  name: 'Apex Night Racing',
  colours: {
    background: '#080b1a', topBar: '#0b1024', panel: '#121935', raised: '#1c2650', line: '#2f3d73', accent: '#3f6ff0',
    highlight: '#ff9f45', heading: '#f2f4ff', mainButtonText: '#121935', text: '#e6e9f7', quietText: '#9aa5cc',
    error: '#ff7a7a', stopButton: '#3d1a26', stopButtonText: '#ffb3c0',
  },
};

/** Changing, saving and loading the look, for the admin. A picture with "<script" in it is refused. */
async function branding(req: IncomingMessage, res: ServerResponse, url: URL) {
  const chunks: Buffer[] = [];
  for await (const chunk of req) chunks.push(chunk as Buffer);
  const body = Buffer.concat(chunks);
  if (req.method === 'PUT' && url.pathname === '/api/branding') {
    const form = await new Response(body, { headers: { 'content-type': req.headers['content-type'] ?? '' } }).formData();
    const change = JSON.parse(String(form.get('branding'))) as { name?: string; colours: Branding['colours']; reset: Part[] };
    const pictures = { ...look.pictures };
    for (const part of PARTS) {
      if (change.reset.includes(part)) delete pictures[part];
      const file = form.get(part);
      if (!(file instanceof File)) continue;
      const bytes = Buffer.from(await file.arrayBuffer());
      if (bytes.includes('<script')) throw new Fail(400, 'This SVG has a script in it, so it was not used. Choose another file.', part);
      pictures[part] = { type: file.type, bytes, version: Date.now() };
    }
    look = { name: change.name, colours: change.colours, pictures };
    log('Alex changed the branding.');
    return json(res, 200, brandingView());
  }
  if (req.method === 'GET' && url.pathname === '/api/branding/brandfiles') {
    res.setHeader('Content-Type', 'application/zip');
    res.setHeader('Content-Disposition', 'attachment; filename="vroomserv-brandfiles.zip"');
    return void res.end(EMPTY_ZIP);
  }
  if (req.method === 'POST' && url.pathname === '/api/branding/brandfiles') {
    if (body.subarray(0, 2).toString() !== 'PK') throw new Fail(400, 'That file is not a zip.', 'brandfiles');
    if (url.searchParams.get('check') === 'true') return json(res, 200, { name: sampleLook.name, logo: null });
    look = { ...sampleLook, pictures: {} };
    log('Alex loaded brandfiles.');
    return json(res, 200, brandingView());
  }
  throw new Fail(404, 'Not found.');
}

type Handler = (ctx: {
  user: MockUser; body: Record<string, unknown>; args: string[]; query: URLSearchParams; res: ServerResponse;
}) => unknown;

const routes: [string, RegExp, Handler][] = [
  ['GET', /^\/api\/auth\/me$/, ({ user }) => me(user)],
  ['POST', /^\/api\/auth\/logout$/, ({ res }) => void res.setHeader('Set-Cookie', 'mock=; Path=/; Max-Age=0')],
  ['POST', /^\/api\/auth\/change-password$/, ({ user, body }) => {
    if (body.currentPassword !== user.password) throw new Fail(400, 'The current password is wrong.');
    user.password = String(body.newPassword);
    user.mustChange = false;
    user.temporaryPasswordPending = false;
    return me(user);
  }],
  ['GET', /^\/api\/users$/, () => state.users.map(publicUser)],
  ['POST', /^\/api\/users$/, ({ body }) => {
    const username = String(body.username);
    if (state.users.some((u) => u.username.toLowerCase() === username.toLowerCase())) throw new Fail(409, 'That username is taken.');
    const password = temporaryPassword();
    const user: MockUser = { id: nextId++, username, role: 'driver', online: false, temporaryPasswordPending: true, password, mustChange: true };
    state.users.push(user);
    log(`Added the account ${username}`);
    return { user: publicUser(user), temporaryPassword: password };
  }],
  ['POST', /^\/api\/users\/([^/]+)\/reset-password$/, ({ args }) => {
    const user = state.users.find((u) => u.id === Number(args[0]));
    if (!user) throw new Fail(404, 'No such account.');
    Object.assign(user, { password: temporaryPassword(), mustChange: true, temporaryPasswordPending: true });
    return { temporaryPassword: user.password };
  }],
  ['DELETE', /^\/api\/users\/([^/]+)$/, ({ args }) => void (state.users = state.users.filter((u) => u.id !== Number(args[0])))],
  ['GET', /^\/api\/catalogue$/, () => catalogue()],
  ['GET', /^\/api\/catalogue\/cars\/([^/]+)\/skins$/, ({ args, query }) => {
    const version = query.get('version');
    const car = state.cars.find((c) => c.id === args[0] && (!version || c.version === version));
    if (!car) throw new Fail(404, 'No such car.');
    return Array.from({ length: car.skinCount }, (_, i) => ({ id: `skin_${i}`, name: `Livery ${i + 1}`, thumbUrl: car.thumbUrl }));
  }],
  ['GET', /^\/api\/settings\/schema$/, () => schema],
  ['GET', /^\/api\/events$/, ({ user }) => state.events.map((e) => summaryFor(user, e))],
  ['GET', /^\/api\/events\/new$/, () => usualInput()],
  ['GET', /^\/api\/events\/([^/]+)$/, ({ user, args }) => detail(user, find(args[0]!))],
  ['POST', /^\/api\/events$/, ({ user, body, query }) => {
    const input = withVersions(body as unknown as EventInput, user.id);
    const event: MockEvent = { input, ownerId: user.id, summary: summarise(state, nextId++, input, { ownerName: user.username }) };
    state.events.unshift(event);
    log(`${user.username} saved ${input.name}`);
    if (query.get('prepare') === 'true') prepare(event);
    else eventsChanged();
    return detail(user, event);
  }],
  ['PUT', /^\/api\/events\/([^/]+)$/, ({ user, args, body, query }) => {
    const event = find(args[0]!);
    if (event.summary.running || event.summary.state === 'preparing') throw new Fail(409, 'Stop the race before changing this event.');
    event.input = withVersions(body as unknown as EventInput, user.id);
    event.summary = summarise(state, event.summary.id, event.input, { ownerName: event.summary.ownerName, imported: event.summary.imported });
    if (query.get('prepare') === 'true') prepare(event);
    else eventsChanged();
    return detail(user, event);
  }],
  ['DELETE', /^\/api\/events\/([^/]+)$/, ({ args }) => {
    if (find(args[0]!).summary.running) throw new Fail(409, 'Stop the race before deleting this event.');
    state.events = state.events.filter((e) => e.summary.id !== Number(args[0]));
    eventsChanged();
  }],
  ['POST', /^\/api\/events\/([^/]+)\/duplicate$/, ({ user, args }) => {
    const source = find(args[0]!);
    const input = { ...source.input, name: `${source.input.name} copy` };
    const event: MockEvent = { input, ownerId: user.id, summary: summarise(state, nextId++, input, { ownerName: user.username, state: source.summary.state }) };
    state.events.unshift(event);
    eventsChanged();
    return detail(user, event);
  }],
  ['POST', /^\/api\/events\/([^/]+)\/get-ready$/, ({ args, res }) => {
    prepare(find(args[0]!));
    res.statusCode = 202;
  }],
  ['POST', /^\/api\/events\/([^/]+)\/start$/, ({ user, args, body }) => {
    const event = find(args[0]!);
    if (state.race.driverCount > 0 && body.confirm !== true) {
      throw new Fail(409, 'Drivers are connected.', 'driversConnected', { drivers: state.race.drivers });
    }
    setRace({ ...stoppedRace(), state: 'starting', event: event.summary });
    log(`${user.username} started ${event.summary.name}`);
    setTimeout(() => setRace(runningRace(state, event, 0, 'practice', event.input.sessions.practice.minutes * 60)), 2000);
    return state.race;
  }],
  ['GET', /^\/api\/race$/, () => state.race],
  ['POST', /^\/api\/race\/stop$/, ({ user, body }) => {
    if (state.race.driverCount > 0 && body.confirm !== true) {
      throw new Fail(409, 'Drivers are connected.', 'driversConnected', { drivers: state.race.drivers });
    }
    log(`${user.username} stopped ${state.race.event?.name ?? 'the race'}`);
    setRace(stoppedRace());
    return state.race;
  }],
  ['GET', /^\/api\/activity$/, () => state.activity.slice(0, 50)],
  ['GET', /^\/api\/events\/([^/]+)\/downloads$/, ({ user, args }) => plan(user.id, find(args[0]!).input)],
  ['POST', /^\/api\/events\/([^/]+)\/use-new-versions$/, ({ user, args }) => {
    const event = find(args[0]!);
    if (!canEdit(user, event)) throw new Fail(403, 'Only the owner or the admin can change this event.');
    const newest = (id: string) => {
      const same = state.cars.filter((c) => c.id === id);
      return (same.find((c) => c.owners.includes(event.changedBy ?? 0)) ?? same[0])!.version;
    };
    event.input = {
      ...event.input,
      cars: event.input.cars.map((c) =>
        state.cars.some((x) => x.id === c.carId && x.version === c.version) ? c : { ...c, version: newest(c.carId) },
      ),
    };
    prepare(event);
    return detail(user, event);
  }],
  ['GET', /^\/api\/helper\/status$/, ({ user }) => status(user.id)],
  ['GET', /^\/api\/helper\/people$/, () => people()],
  ['POST', /^\/api\/helper\/pairing-code$/, () => ({ code: 'K7QM4XPD', expiresAt: new Date(Date.now() + 600_000).toISOString() })],
  ['POST', /^\/api\/helper\/disconnect$/, ({ user }) => {
    delete state.pcs[user.id];
    helperChanged();
  }],
  ['POST', /^\/api\/helper\/disconnect\/([^/]+)$/, ({ args }) => {
    delete state.pcs[Number(args[0])];
    helperChanged();
  }],
  ['GET', /^\/api\/race-server$/, () => ({ ready: true })],
  ['GET', /^\/api\/downloads\/(cars|tracks)\/([^/]+)$/, ({ args, query, res }) => {
    const list: { id: string; version: string; owners: number[] }[] = args[0] === 'cars' ? catalogue().cars : catalogue().tracks;
    const version = query.get('version');
    const entry = list.find((e) => e.id === args[1] && (!version || e.version === version));
    sendZip(res, entry?.owners ?? [], args[1]!);
  }],
  ['GET', /^\/api\/downloads\/events\/([^/]+)$/, ({ user, args, query, res }) => {
    const event = find(args[0]!);
    const part = plan(user.id, event.input).parts.find((p) => p.userId === Number(query.get('from')));
    if (!part) throw new Fail(409, 'What you need has changed. Try again.', 'planChanged');
    sendZip(res, [part.userId], `${event.summary.name} from ${part.username}`);
  }],
];

async function readBody(req: IncomingMessage): Promise<Record<string, unknown>> {
  let text = '';
  for await (const chunk of req) text += chunk;
  return text ? (JSON.parse(text) as Record<string, unknown>) : {};
}

function json(res: ServerResponse, status: number, value: unknown) {
  res.statusCode = status;
  res.setHeader('Content-Type', 'application/json');
  res.end(JSON.stringify(value));
}

const userOf = (req: IncomingMessage) => {
  const id = /(?:^|; )mock=([^;]+)/.exec(req.headers.cookie ?? '')?.[1];
  return state.users.find((u) => u.id === Number(id));
};

async function handle(req: IncomingMessage, res: ServerResponse, next: () => void) {
  const url = new URL(req.url ?? '/', 'http://mock');
  const path = url.pathname;
  const method = req.method ?? 'GET';

  if (path.startsWith('/mock-assets/')) {
    const file = join(assets, basename(path));
    if (!existsSync(file)) return json(res, 404, { message: 'No such picture.' });
    if (Date.now() < state.picturesFrom) {
      res.setHeader('Cache-Control', 'no-store');
      return json(res, 404, { message: 'Not uploaded yet.' });
    }
    res.setHeader('Content-Type', file.endsWith('.png') ? 'image/png' : 'image/jpeg');
    res.setHeader('Cache-Control', 'max-age=3600');
    return void createReadStream(file).pipe(res);
  }
  if (path.startsWith('/branding/')) {
    const picture = look.pictures[basename(path) as Part];
    if (!picture) return json(res, 404, { message: 'There is no picture.' });
    res.setHeader('Content-Type', picture.type);
    res.setHeader('Content-Security-Policy', "default-src 'none'; style-src 'unsafe-inline'; img-src data:; sandbox");
    return void res.end(picture.bytes);
  }
  if (!path.startsWith('/api/') && !path.startsWith('/hubs/')) return next();

  try {
    if (path === '/api/branding' && method === 'GET') return json(res, 200, brandingView());
    if (path === '/api/branding' || path.startsWith('/api/branding/')) {
      if (userOf(req)?.role !== 'admin') throw new Fail(userOf(req) ? 403 : 401, 'Only the admin can do this.');
      return await branding(req, res, url);
    }
    if (path === '/hubs/app/negotiate') {
      if (!userOf(req)) throw new Fail(401, 'Sign in first.');
      const connectionId = Math.random().toString(36).slice(2);
      return json(res, 200, {
        negotiateVersion: 1, connectionId, connectionToken: connectionId,
        availableTransports: [{ transport: 'WebSockets', transferFormats: ['Text', 'Binary'] }],
      });
    }
    const body = method === 'GET' ? {} : await readBody(req);
    if (path === '/api/__mock') {
      control(body);
      return json(res, 200, {});
    }
    if (path === '/api/auth/login' && method === 'POST') {
      const user = state.users.find((u) => u.username.toLowerCase() === String(body.username).toLowerCase());
      if (!user || user.password !== body.password) throw new Fail(401, 'Wrong username or password.');
      res.setHeader('Set-Cookie', `mock=${user.id}; Path=/; HttpOnly; SameSite=Strict`);
      return json(res, 200, me(user));
    }
    const user = userOf(req);
    if (!user) throw new Fail(401, 'Sign in first.');
    if (user.mustChange && !/^\/api\/auth\/(me|logout|change-password)$/.test(path)) {
      throw new Fail(403, 'Change your password first.', 'mustChangePassword');
    }
    for (const [verb, pattern, handler] of routes) {
      const match = verb === method && pattern.exec(path);
      if (!match) continue;
      const result = handler({ user, body, args: match.slice(1).map(decodeURIComponent), query: url.searchParams, res });
      if (res.writableEnded) return;
      if (result === undefined) {
        if (res.statusCode === 200) res.statusCode = 204;
        return void res.end();
      }
      return json(res, 200, result);
    }
    throw new Fail(404, 'Not found.');
  } catch (error) {
    if (error instanceof Fail) return json(res, error.status, { message: error.message, code: error.code, ...error.extra });
    console.error(error);
    return json(res, 500, { message: 'The mock failed.' });
  }
}

function hub(server: Server) {
  const wss = new WebSocketServer({ noServer: true });
  server.on('upgrade', (req, socket, head) => {
    if (!req.url?.startsWith('/hubs/app')) return;
    wss.handleUpgrade(req, socket, head, (ws) => {
      let ready = false;
      ws.on('message', (data) => {
        if (!ready) {
          ready = true;
          ws.send('{}' + RECORD);
          sockets.add(ws);
        }
        if (String(data).includes('"type":7')) ws.close();
      });
      const ping = setInterval(() => ready && ws.send('{"type":6}' + RECORD), 10_000);
      ws.on('close', () => {
        clearInterval(ping);
        sockets.delete(ws);
      });
    });
  });
}

export function mockApi(): Plugin {
  return {
    name: 'mock-api',
    configureServer(server) {
      if (server.httpServer) hub(server.httpServer as Server);
      server.middlewares.use((req, res, next) => void handle(req, res, next));
    },
    configurePreviewServer(server) {
      hub(server.httpServer as Server);
      server.middlewares.use((req, res, next) => void handle(req, res, next));
    },
  };
}
