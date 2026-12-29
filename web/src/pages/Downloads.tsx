import { useMemo, useState } from 'react';
import type { Person } from '../api/types.ts';
import { DownloadLink } from '../components/DownloadLink.tsx';
import { PersonFilter } from '../components/PersonFilter.tsx';
import { Plan } from '../components/Plan.tsx';
import { Empty, LoadError, Loading, Thumb } from '../components/ui.tsx';
import { useIncremental } from '../components/useIncremental.ts';
import { modUrl } from '../lib/download.ts';
import { formatBytes } from '../lib/format.ts';
import {
  anyOnline, entryKey, nameList, ownerNames, ownership, severalVersions, versionLabel, type Entry, type Ownership,
} from '../lib/library.ts';
import { useApp } from '../state/app.tsx';

function CurrentRace() {
  const { race } = useApp();
  const status = race.data;
  const event = status?.event;
  if (!status || !event || status.state === 'stopped') return null;

  return (
    <div className="box current">
      <p className="tan">For the current race</p>
      <h2>{event.name}</h2>
      <Plan key={event.id} eventId={event.id} />
    </div>
  );
}

interface Item extends Entry {
  name: string;
  original: boolean;
  sizeBytes: number;
  image?: string | null;
  text: string;
}

function Row(props: { kind: 'car' | 'track'; item: Item; label: string; own: Ownership; people: Person[] }) {
  const { item, own } = props;
  const names = ownerNames(item.owners, props.people);
  const offline = props.people.length > 0 && !anyOnline(item.owners, props.people);
  const size = formatBytes(item.sizeBytes);

  return (
    <li className="need">
      <Thumb src={item.image} />
      <div>
        <h3>
          {item.name}
          {props.label && <em className="ver">{props.label}</em>}
        </h3>
        <span className="dim">
          {item.original ? (
            <>
              <span className="wide-only">Original game or DLC</span>
              <span className="phone-only">You need to own this</span>
            </>
          ) : (
            <>
              {size}
              {names.length > 0 && (
                <>
                  <span className="wide-only">, from {nameList(names)}</span>
                  <span className="phone-only">
                    , {names.length === 1 ? `from ${names[0]}` : names.length > 3 ? nameList(names) : names.join(', ')}
                  </span>
                </>
              )}
            </>
          )}
        </span>
        {!item.original && own === 'different' && (
          <span className="tan phone-only other-version">You have a different version</span>
        )}
      </div>
      {item.original ? (
        <span className="dim wide-only">You need to own this</span>
      ) : own === 'have' ? (
        <span className="ok">You have this</span>
      ) : (
        <>
          {own === 'different' && <span className="tan small wide-only">You have a different version</span>}
          {offline ? (
            <span className="dim">
              <span className="wide-only">
                {nameList(names)} {names.length === 1 ? 'is' : 'are'} offline
              </span>
              <span className="phone-only">Offline</span>
            </span>
          ) : (
            <DownloadLink
              className="get"
              href={modUrl(props.kind, item.id, item.version)}
              label={`Download ${item.name}${props.label ? `, ${props.label}` : ''}`}
            >
              Download
            </DownloadLink>
          )}
        </>
      )}
    </li>
  );
}

export function Downloads() {
  const { catalogue, people, me } = useApp();
  const [kind, setKind] = useState<'cars' | 'tracks'>('cars');
  const [search, setSearch] = useState('');
  const [person, setPerson] = useState<number | null>(null);
  const data = catalogue.data;
  const persons = people.data ?? [];

  const all = useMemo<Item[]>(
    () =>
      kind === 'cars'
        ? (data?.cars ?? []).map((c) => ({ ...c, image: c.thumbUrl, text: `${c.name} ${c.brand ?? ''}` }))
        : (data?.tracks ?? []).map((t) => ({ ...t, image: t.layouts[0]?.previewUrl, text: t.name })),
    [data, kind],
  );
  const several = useMemo(() => severalVersions(all), [all]);
  const items = useMemo(() => {
    const words = search.trim().toLowerCase();
    return all
      .filter((i) => (!words || i.text.toLowerCase().includes(words)) && (person === null || i.owners.includes(person)))
      .sort(
        (a, b) =>
          Number(a.original) - Number(b.original) ||
          (a.original ? 0 : b.sizeBytes - a.sizeBytes) ||
          a.name.localeCompare(b.name),
      );
  }, [all, search, person]);

  const list = useIncremental(items, `${kind}:${search}:${person}`);

  return (
    <div className="pg downloads">
      <h1>Downloads</h1>
      <div className="cols">
        <div className="downloads-main">
          <div className="row library-head">
            <div className="tabs" role="group" aria-label="Show">
              {(['cars', 'tracks'] as const).map((k) => (
                <button key={k} type="button" aria-pressed={kind === k} onClick={() => { setKind(k); setSearch(''); }}>
                  {k === 'cars' ? 'Cars' : 'Tracks'}
                  {data && <span className="wide-only"> {data[k].length}</span>}
                </button>
              ))}
            </div>
            <input
              type="search"
              className="search"
              placeholder={`Search ${kind}`}
              aria-label={`Search ${kind}`}
              value={search}
              onChange={(e) => setSearch(e.target.value)}
            />
            <PersonFilter value={person} onChange={setPerson} kind={kind} />
          </div>
          {!data ? (
            catalogue.error ? (
              <LoadError message={catalogue.error} retry={() => void catalogue.reload()} />
            ) : (
              <Loading what="the catalogue" />
            )
          ) : items.length === 0 ? (
            <Empty>
              {data[kind].length === 0 ? 'The catalogue is empty. It fills when Vroom Helper connects.' : `No ${kind} match.`}
            </Empty>
          ) : (
            <ul className="list download-list">
              {list.visible.map((i) => (
                <Row
                  key={entryKey(i)}
                  kind={kind === 'cars' ? 'car' : 'track'}
                  item={i}
                  label={versionLabel(i, several, persons)}
                  own={ownership(i, all, me.id)}
                  people={persons}
                />
              ))}
            </ul>
          )}
          {list.rest > 0 && (
            <div className="more" ref={list.sentinel}>
              <button type="button" className="btn sm" onClick={list.more}>
                Show more
              </button>
            </div>
          )}
        </div>
        <aside className="downloads-side">
          <CurrentRace />
          <div className="box how wide-only">
            <h2>How to install</h2>
            <ol>
              <li>Download the zip.</li>
              <li>Drag it into Content Manager.</li>
              <li>Open the menu at the top right and press Install.</li>
            </ol>
          </div>
        </aside>
      </div>
    </div>
  );
}
