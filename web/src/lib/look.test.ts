import { describe, expect, it } from 'vitest';
import type { Branding } from '../api/types.ts';
import { changeBody, draftOf, hasChanges, lookOf, normaliseHex, textOnAccent } from './look.ts';

const nothing: Branding = { colours: {} };
const saved: Branding = { name: 'Apex', logo: '/branding/logo?v=1', colours: { accent: '#3f6ff0' } };

describe('text on the accent', () => {
  it('stays white while it can be read', () => {
    expect(textOnAccent('#2f9460')).toBe('#fff');
    expect(textOnAccent('#3f6ff0')).toBe('#fff');
  });

  it('turns dark on a light accent', () => {
    expect(textOnAccent('#ffd000')).toBe('#000');
    expect(textOnAccent('#ffffff')).toBe('#000');
  });
});

describe('order of looks', () => {
  const build = { name: 'Own', logo: 'own.webp', favicon: 'own.png' };

  it('takes the server value first, then the build', () => {
    expect(lookOf(saved, build)).toEqual({ name: 'Apex', logo: '/branding/logo?v=1', background: undefined, icon: 'own.png' });
  });

  it('keeps the build look when the server has nothing', () => {
    expect(lookOf({ name: null, logo: null, colours: {} }, build)).toMatchObject({ name: 'Own', logo: 'own.webp' });
    expect(lookOf(nothing, { name: 'vroomserv' })).toEqual({ name: 'vroomserv' });
  });
});

describe('unsaved changes', () => {
  it('has none straight after loading', () => {
    expect(hasChanges(draftOf(saved), saved)).toBe(false);
    expect(hasChanges(draftOf(nothing), nothing)).toBe(false);
  });

  it('sees a changed name, colour or picture', () => {
    expect(hasChanges({ ...draftOf(saved), name: 'Other' }, saved)).toBe(true);
    expect(hasChanges({ ...draftOf(saved), colours: {} }, saved)).toBe(true);
    expect(hasChanges({ ...draftOf(saved), pictures: { logo: null } }, saved)).toBe(true);
  });
});

describe('what is sent', () => {
  it('sends only the changed pictures and lists the reset ones', () => {
    const icon = new File(['<svg/>'], 'icon.svg', { type: 'image/svg+xml' });
    const body = changeBody({ name: ' Apex ', colours: { accent: '#3f6ff0' }, pictures: { icon, logo: null } });
    expect(JSON.parse(body.get('branding') as string)).toEqual({ name: 'Apex', colours: { accent: '#3f6ff0' }, reset: ['logo'] });
    expect([...body.keys()]).toEqual(['branding', 'icon']);
  });

  it('leaves out an empty name', () => {
    const body = changeBody({ name: '  ', colours: {}, pictures: {} });
    expect(JSON.parse(body.get('branding') as string)).toEqual({ colours: {}, reset: [] });
  });
});

describe('typed colours', () => {
  it('accepts hex only', () => {
    expect(normaliseHex('2F9460')).toBe('#2f9460');
    expect(normaliseHex('#abc')).toBe('#aabbcc');
    expect(normaliseHex('green')).toBeNull();
    expect(normaliseHex('#12345')).toBeNull();
  });
});
