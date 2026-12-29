// What the screens work out from the catalogue, the people sharing and a download plan.
import type { DownloadPlan, Outdated, Person, PlanItem } from '../api/types.ts';
import { joinWords, plural } from './format.ts';

export interface Entry {
  id: string;
  version: string;
  owners: number[];
}

/** One catalogue entry: an id can have several, one per version. */
export const entryKey = (entry: { id: string; version: string }) => `${entry.id}@${entry.version}`;

/**
 * The entry with this id and version. Without a version (events from before versions existed) the
 * signed-in user's own entry, otherwise the first.
 */
export function findEntry<T extends Entry>(list: T[], id: string, version?: string | null, me?: number): T | undefined {
  if (version != null) return list.find((e) => e.id === id && e.version === version);
  const same = list.filter((e) => e.id === id);
  return same.find((e) => me !== undefined && e.owners.includes(me)) ?? same[0];
}

/** "Sam", "Alex and Sam", "A, B and C", "Alex, Sam and 3 others". */
export function nameList(names: string[]): string {
  if (names.length <= 3) return joinWords(names);
  return `${names[0]}, ${names[1]} and ${names.length - 2} others`;
}

export function ownerNames(owners: number[], people: Person[]): string[] {
  return [...owners]
    .sort((a, b) => a - b)
    .flatMap((id) => {
      const person = people.find((p) => p.userId === id);
      return person ? [person.username] : [];
    });
}

export const anyOnline = (owners: number[], people: Person[]) =>
  owners.some((id) => people.some((p) => p.userId === id && p.connected));

/** The ids that have more than one version in the list. */
export function severalVersions(list: Entry[]): Set<string> {
  const seen = new Set<string>();
  const several = new Set<string>();
  for (const { id } of list) (seen.has(id) ? several : seen).add(id);
  return several;
}

/** "Sam's version", only for an id with several entries. */
export function versionLabel(entry: Entry, several: Set<string>, people: Person[]): string {
  const first = several.has(entry.id) ? ownerNames(entry.owners, people)[0] : undefined;
  return first ? `${first}'s version` : '';
}

export type Ownership = 'have' | 'different' | 'none';

export function ownership(entry: Entry, list: Entry[], me: number): Ownership {
  if (entry.owners.includes(me)) return 'have';
  return list.some((e) => e.id === entry.id && e.owners.includes(me)) ? 'different' : 'none';
}

const counted = (items: PlanItem[], kind: PlanItem['kind']) => items.filter((i) => i.kind === kind).length;

/** What is still needed: "1 track and 2 cars". Empty when nothing is. */
export function neededSummary(plan: DownloadPlan): string {
  const needed = [...plan.parts.flatMap((p) => p.items), ...plan.missing];
  return joinWords(
    (['track', 'car'] as const).flatMap((kind) => {
      const count = counted(needed, kind);
      return count ? [plural(count, kind)] : [];
    }),
  );
}

/** "You already have the other car". Empty when the user has none of it. */
export function haveSummary(plan: DownloadPlan): string {
  const needed = [...plan.parts.flatMap((p) => p.items), ...plan.missing];
  const had = (['track', 'car'] as const).flatMap((kind) => {
    const count = counted(plan.have, kind);
    if (!count) return [];
    const words = ['the', ...(counted(needed, kind) ? ['other'] : []), count === 1 ? kind : plural(count, kind)];
    return [words.join(' ')];
  });
  return had.length ? `You already have ${joinWords(had)}` : '';
}

export const itemNames = (items: { name: string }[]) => nameList(items.map((i) => i.name));

export interface Chosen {
  /** What to call it: a car's brand, otherwise its name. */
  label: string;
  owners: number[];
}

/** Says which chosen mods nobody can download for now. Empty when every one has an owner online. */
export function offlineNote(chosen: Chosen[], people: Person[]): string {
  if (!people.length) return '';
  const away = chosen.filter((c) => c.owners.length && !anyOnline(c.owners, people));
  if (!away.length) return '';
  const names = ownerNames([...new Set(away.flatMap((c) => c.owners))], people);
  if (!names.length) return '';
  const one = names.length === 1;
  const mods = nameList([...new Set(away.map((c) => `the ${c.label}`))]);
  return `${nameList(names)} ${one ? 'is' : 'are'} offline. You can still create and start this event, but nobody can download ${mods} until ${one ? `${names[0]} is` : 'they are'} back.`;
}

/** The name of who changed it is left out when the server gives none, or the mods had different people. */
export function outdatedText(items: Outdated[], people: Person[]): string {
  const names = nameList(items.map((i) => `the ${i.name}`));
  const who = new Set(items.map((i) => i.changedBy ?? null));
  const [only] = who;
  const by = who.size === 1 && only != null ? ownerNames([only], people)[0] : undefined;
  const changed = by ? `${by} changed ${names}.` : `${names.charAt(0).toUpperCase()}${names.slice(1)} changed.`;
  const versions = items.length === 1 ? 'The version' : 'The versions';
  return `${changed} ${versions} this event uses can no longer be downloaded.`;
}
