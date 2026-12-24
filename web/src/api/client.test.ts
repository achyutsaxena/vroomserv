import { afterEach, describe, expect, it, vi } from 'vitest';
import { ApiError, onApiError, request } from './client.ts';
import { api } from './index.ts';
import type { EventInput } from './types.ts';

const reply = (status: number, body: string) => vi.fn(async () => new Response(status === 204 ? null : body, { status }));

afterEach(() => vi.unstubAllGlobals());

describe('events', () => {
  it('asks for preparing only when told to', async () => {
    const fetched = vi.fn(async (_path: string, _init?: RequestInit) => new Response('{}', { status: 200 }));
    vi.stubGlobal('fetch', fetched);
    const input = {} as EventInput;
    await api.createEvent(input, true);
    await api.createEvent(input, false);
    await api.updateEvent(7, input, true);
    expect(fetched.mock.calls.map((c) => c[0])).toEqual([
      '/api/events?prepare=true',
      '/api/events',
      '/api/events/7?prepare=true',
    ]);
  });
});

describe('request', () => {
  it('passes on the message, code and extra fields, and tells listeners', async () => {
    vi.stubGlobal('fetch', reply(409, '{"message":"Drivers are connected.","code":"driversConnected","drivers":[{"name":"A"}]}'));
    const heard = vi.fn();
    const stop = onApiError(heard);
    const error = await request('POST', '/api/race/stop', { confirm: false }).catch((e: unknown) => e);
    stop();
    expect(error).toBeInstanceOf(ApiError);
    expect(error).toMatchObject({ status: 409, code: 'driversConnected', message: 'Drivers are connected.' });
    expect((error as ApiError).body.drivers).toHaveLength(1);
    expect(heard).toHaveBeenCalledOnce();
  });

  it('gives a plain sentence when the reply is not JSON', async () => {
    vi.stubGlobal('fetch', reply(502, '<html>bad gateway</html>'));
    await expect(request('GET', '/api/race')).rejects.toThrow('The server has a problem. Try again in a moment.');
  });

  it('explains when the server cannot be reached', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => Promise.reject(new TypeError('failed'))));
    await expect(request('GET', '/api/race')).rejects.toMatchObject({ status: 0 });
  });

  it('handles 204', async () => {
    vi.stubGlobal('fetch', reply(204, ''));
    await expect(request('POST', '/api/auth/logout')).resolves.toBeUndefined();
  });
});
