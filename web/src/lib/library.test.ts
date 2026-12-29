import { describe, expect, it } from 'vitest';
import type { DownloadPlan, Person, PlanItem } from '../api/types.ts';
import {
  findEntry, haveSummary, nameList, neededSummary, offlineNote, outdatedText, ownerNames, ownership,
  severalVersions, versionLabel,
} from './library.ts';

const person = (userId: number, username: string, connected = true): Person =>
  ({ userId, username, connected, carCount: 1, trackCount: 1 });
const people = [person(1, 'Alex'), person(2, 'Sam'), person(3, 'Jordan', false)];

const list = [
  { id: 'porsche', version: 'a', owners: [1] },
  { id: 'porsche', version: 'b', owners: [2] },
  { id: 'auriel', version: 'a', owners: [2, 1] },
];

const item = (kind: PlanItem['kind'], name: string): PlanItem => ({ kind, id: name, version: 'a', name, sizeBytes: 1 });
const plan = (rest: Partial<DownloadPlan>): DownloadPlan => ({ parts: [], have: [], missing: [], original: [], ...rest });

describe('owners', () => {
  it('lists names by user id and shortens long lists', () => {
    expect(ownerNames([2, 1], people)).toEqual(['Alex', 'Sam']);
    expect(nameList(['Sam'])).toBe('Sam');
    expect(nameList(['Alex', 'Sam'])).toBe('Alex and Sam');
    expect(nameList(['A', 'B', 'C'])).toBe('A, B and C');
    expect(nameList(['Alex', 'Sam', 'C', 'D', 'E'])).toBe('Alex, Sam and 3 others');
  });

  it('names a version only when the id has several', () => {
    const several = severalVersions(list);
    expect(versionLabel(list[1]!, several, people)).toBe("Sam's version");
    expect(versionLabel(list[2]!, several, people)).toBe('');
  });

  it('tells what the user has', () => {
    expect(ownership(list[0]!, list, 1)).toBe('have');
    expect(ownership(list[1]!, list, 1)).toBe('different');
    expect(ownership(list[1]!, list, 3)).toBe('none');
  });

  it('finds the exact version, or without one the user\'s own entry', () => {
    expect(findEntry(list, 'porsche', 'b')).toBe(list[1]);
    expect(findEntry(list, 'porsche', 'gone')).toBeUndefined();
    expect(findEntry(list, 'porsche', null, 2)).toBe(list[1]);
    expect(findEntry(list, 'porsche')).toBe(list[0]);
  });
});

describe('download plan', () => {
  const parts = [{ userId: 2, username: 'Sam', online: true, sizeBytes: 1, items: [item('track', 'Road Atlanta'), item('car', 'BMW')] }];

  it('counts what is needed, missing items included', () => {
    expect(neededSummary(plan({ parts }))).toBe('1 track and 1 car');
    expect(neededSummary(plan({ parts, missing: [item('car', 'M4')] }))).toBe('1 track and 2 cars');
    expect(neededSummary(plan({ have: [item('car', 'Auriel')] }))).toBe('');
  });

  it('says what the user already has', () => {
    expect(haveSummary(plan({ parts, have: [item('car', 'Auriel')] }))).toBe('You already have the other car');
    expect(haveSummary(plan({ have: [item('track', 'VIR'), item('car', 'A'), item('car', 'B')] })))
      .toBe('You already have the track and the 2 cars');
    expect(haveSummary(plan({ parts }))).toBe('');
  });
});

describe('notes', () => {
  it('warns only when no owner is online', () => {
    expect(offlineNote([{ label: 'Porsche', owners: [1, 3] }], people)).toBe('');
    expect(offlineNote([{ label: 'BMW', owners: [3] }], people)).toBe(
      'Jordan is offline. You can still create and start this event, but nobody can download the BMW until Jordan is back.',
    );
  });

  it('says who changed an outdated mod', () => {
    const old = { kind: 'car' as const, id: 'p', name: 'Porsche', hasNew: true };
    expect(outdatedText([{ ...old, changedBy: 2 }], people))
      .toBe('Sam changed the Porsche. The version this event uses can no longer be downloaded.');
    expect(outdatedText([old], people)).toBe('The Porsche changed. The version this event uses can no longer be downloaded.');
  });
});
