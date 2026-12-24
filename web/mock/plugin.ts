// Dev only: answers docs/api.md from memory so the screens work without the server.
// POST /api/__mock {"do": "..."} switches between states; see `control` below.
import { createReadStream, existsSync } from 'node:fs';
import type { IncomingMessage, Server, ServerResponse } from 'node:http';
import { basename, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import type { Plugin } from 'vite';
import { WebSocketServer, type WebSocket } from 'ws';
import type { EventInput, Me } from '../src/api/types.ts';
import {
  makeState, runningRace, schema, stoppedRace, summarise, usualInput,
  type MockEvent, type MockState, type MockUser,
} from './data.ts';

const assets = fileURLToPath(new URL('../../design/assets/', import.meta.url));
const RECORD = '\x1e';

let state: MockState = makeState();
let nextId = 100;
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
const publicUser = ({ password: _password, mustChange: _mustChange, ...user }: MockUser) => user;

function canEdit(user: MockUser, e: MockEvent) {
  return user.role === 'admin' || e.ownerId === user.id;
}
const summaryFor = (user: MockUser, e: MockEvent) => ({ ...e.summary, canEdit: canEdit(user, e) });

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

function control(body: Record<string, unknown>) {
  switch (body.do) {
    case 'reset':
      state = makeState();
      break;
    case 'helper':
      state.helper = { ...state.helper, connected: body.connected === true, paired: body.paired !== false };
      push('helperChanged', state.helper);
      if (state.helper.connected) prepareWaiting();
      break;
    case 'race': {
      const event = state.events[0]!;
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
      const spa = find(4).summary;
      spa.state = 'preparing';
      Object.assign(find(3).summary, { state: 'draft', problem: 'Vroom Helper could not read models_full.ini.' });
      find(2).summary.note = 'Uses Silverstone GP, not Spa.';
      eventsChanged();
      break;
    }
  }
}

const PREPARE_MS = 2500;
let queue: Promise<void> = Promise.resolve();

/** Gets an event ready in the background, one at a time, or marks it as waiting for the helper. */
function prepare(event: MockEvent) {
  event.summary.problem = null;
  if (!state.helper.connected) {
    event.summary.state = 'draft';
    event.summary.waitingForHelper = true;
    return eventsChanged();
  }
  event.summary.state = 'preparing';
  event.summary.waitingForHelper = false;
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

const prepareWaiting = () => state.events.filter((e) => e.summary.waitingForHelper).forEach(prepare);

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
  ['GET', /^\/api\/catalogue$/, () => ({ updatedAt: new Date().toISOString(), cars: state.cars, tracks: state.tracks })],
  ['GET', /^\/api\/catalogue\/cars\/([^/]+)\/skins$/, ({ args }) => {
    const car = state.cars.find((c) => c.id === args[0]);
    if (!car) throw new Fail(404, 'No such car.');
    return Array.from({ length: car.skinCount }, (_, i) => ({ id: `skin_${i}`, name: `Livery ${i + 1}`, thumbUrl: car.thumbUrl }));
  }],
  ['GET', /^\/api\/settings\/schema$/, () => schema],
  ['GET', /^\/api\/events$/, ({ user }) => state.events.map((e) => summaryFor(user, e))],
  ['GET', /^\/api\/events\/new$/, () => usualInput()],
  ['GET', /^\/api\/events\/([^/]+)$/, ({ user, args }) => detail(user, find(args[0]!))],
  ['POST', /^\/api\/events$/, ({ user, body, query }) => {
    const input = body as unknown as EventInput;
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
    event.input = body as unknown as EventInput;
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
  ['GET', /^\/api\/helper\/status$/, () => state.helper],
  ['POST', /^\/api\/helper\/pairing-code$/, () => ({ code: 'K7QM-42XD'.replace('-', ''), expiresAt: new Date(Date.now() + 600_000).toISOString() })],
  ['POST', /^\/api\/helper\/disconnect$/, () => {
    state.helper = { ...state.helper, connected: false, paired: false };
    push('helperChanged', state.helper);
  }],
  ['GET', /^\/api\/downloads\/(cars|tracks|events)\/([^/]+)$/, ({ args, res }) => {
    if (!state.helper.connected) throw new Fail(503, 'Vroom Helper is off.', 'helperOff');
    if (state.failDownloads) throw new Fail(502, 'Vroom Helper did not send the files.');
    res.setHeader('Content-Type', 'application/zip');
    res.setHeader('Content-Disposition', `attachment; filename="${args[1]}.zip"`);
    res.end('PK\x05\x06' + '\0'.repeat(18));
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
  if (!path.startsWith('/api/') && !path.startsWith('/hubs/')) return next();

  try {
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
    if (path === '/api/branding') return json(res, 200, { logo: false });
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
