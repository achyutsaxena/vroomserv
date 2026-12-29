import { useDraggable } from '@dnd-kit/core';
import { memo, useMemo, useState } from 'react';
import type { Car, Track } from '../../api/types.ts';
import { PersonFilter } from '../../components/PersonFilter.tsx';
import { Dot, Empty, LoadError, Loading, Thumb } from '../../components/ui.tsx';
import { useIncremental } from '../../components/useIncremental.ts';
import { layoutPart, plural } from '../../lib/format.ts';
import { anyOnline, entryKey, nameList, ownerNames, severalVersions, versionLabel } from '../../lib/library.ts';
import { useApp } from '../../state/app.tsx';

export type LibraryTab = 'cars' | 'tracks';

/** Who has this entry, or whose version it is, with a dot for whether one of them is online. */
export interface Owner {
  text: string;
  online: boolean;
}

function OwnerLine({ owner }: { owner?: Owner }) {
  if (!owner?.text) return null;
  return (
    <span className="own-line">
      <Dot tone={owner.online ? 'on' : 'off'} />
      {owner.text}
      <span className="sr-only">, {owner.online ? 'online' : 'offline'}</span>
    </span>
  );
}

export function CarCardBody({ car, owner }: { car: Car; owner?: Owner }) {
  return (
    <>
      <Thumb src={car.thumbUrl} />
      <span className="card-text">
        <span className="card-name">{car.name}</span>
        <span className={car.problem ? 'problem' : 'dim'}>{car.problem || plural(car.skinCount, 'skin')}</span>
        <OwnerLine owner={owner} />
      </span>
    </>
  );
}

export function TrackCardBody({ track, owner }: { track: Track; owner?: Owner }) {
  return (
    <>
      <Thumb src={track.layouts[0]?.previewUrl} />
      <span className="card-text">
        <span className="card-name">{track.name}</span>
        <span className={track.layouts.length ? 'dim' : 'problem'}>
          {track.layouts.length ? plural(track.layouts.length, 'layout') : 'No layout that can be raced.'}
        </span>
        <OwnerLine owner={owner} />
      </span>
    </>
  );
}

const CarCard = memo(function CarCard(props: {
  car: Car;
  ownerText: string;
  online: boolean;
  added: number;
  draggable: boolean;
  onAdd: (car: Car) => void;
}) {
  const { car } = props;
  const drag = useDraggable({ id: `car:${entryKey(car)}`, disabled: !props.draggable || Boolean(car.problem) });
  const whose = props.ownerText ? `, ${props.ownerText}` : '';
  return (
    <li ref={drag.setNodeRef} className={`card ${car.problem ? 'unusable' : ''} ${drag.isDragging ? 'lifted' : ''}`}>
      <button
        type="button"
        {...drag.listeners}
        disabled={Boolean(car.problem)}
        onClick={() => props.onAdd(car)}
        aria-label={car.problem ? `${car.name} cannot be used. ${car.problem}` : `Add ${car.name}${whose}`}
      >
        <CarCardBody car={car} owner={{ text: props.ownerText, online: props.online }} />
      </button>
      {props.added > 0 && <span className="added">{props.added} added</span>}
    </li>
  );
});

const TrackCard = memo(function TrackCard(props: {
  track: Track;
  ownerText: string;
  online: boolean;
  chosen: string | null;
  draggable: boolean;
  onAdd: (track: Track, layoutId: string) => void;
}) {
  const { track, chosen } = props;
  const whose = props.ownerText ? `, ${props.ownerText}` : '';
  const unusable = track.layouts.length === 0;
  const drag = useDraggable({ id: `track:${entryKey(track)}`, disabled: !props.draggable || unusable });
  return (
    <li
      ref={drag.setNodeRef}
      className={`card ${unusable ? 'unusable' : ''} ${chosen !== null ? 'chosen' : ''} ${drag.isDragging ? 'lifted' : ''}`}
    >
      <button
        type="button"
        {...drag.listeners}
        disabled={unusable}
        onClick={() => props.onAdd(track, track.layouts[0]?.id ?? '')}
        aria-label={unusable ? `${track.name} cannot be used. It has no layout that can be raced.` : `Use ${track.name}${whose}`}
      >
        <TrackCardBody track={track} owner={{ text: props.ownerText, online: props.online }} />
      </button>
      {chosen !== null && <span className="added">Chosen</span>}
      {track.layouts.length > 1 && (
        <span className="layouts" role="group" aria-label={`${track.name} layouts`}>
          {track.layouts.map((l) => (
            <button key={l.id} type="button" aria-pressed={chosen === l.id} onClick={() => props.onAdd(track, l.id)}>
              {layoutPart(track.name, l.name) || l.name}
            </button>
          ))}
        </span>
      )}
    </li>
  );
});

export function Library(props: {
  tab: LibraryTab;
  onTab: (tab: LibraryTab) => void;
  draggable: boolean;
  /** Cars in the event, by entry key. */
  counts: Record<string, number>;
  /** The entry key of the chosen track. */
  trackKey: string;
  layoutId: string;
  onAddCar: (car: Car) => void;
  onAddTrack: (track: Track, layoutId: string) => void;
}) {
  const { catalogue, people } = useApp();
  const [person, setPerson] = useState<number | null>(null);
  const [search, setSearch] = useState('');
  const { tab } = props;
  const data = catalogue.data;

  const several = useMemo(() => severalVersions((tab === 'cars' ? data?.cars : data?.tracks) ?? []), [data, tab]);
  const persons = people.data ?? [];
  const ownerText = (item: Car | Track) =>
    versionLabel(item, several, persons) || nameList(ownerNames(item.owners, persons));

  const items = useMemo<(Car | Track)[]>(() => {
    const words = search.trim().toLowerCase().split(/\s+/);
    const all: (Car | Track)[] = tab === 'cars' ? (data?.cars ?? []) : (data?.tracks ?? []);
    return all
      .filter((i) => {
        const text = `${i.name} ${'brand' in i ? (i.brand ?? '') : ''} ${i.id}`.toLowerCase();
        return words.every((w) => text.includes(w)) && (person === null || i.owners.includes(person));
      })
      .sort((a, b) => a.name.localeCompare(b.name));
  }, [data, tab, search, person]);
  const list = useIncremental(items, `${tab}:${search}:${person}`);

  return (
    <>
      <div className="row library-head">
        <div className="tabs" role="group" aria-label="Show">
          {(['cars', 'tracks'] as const).map((k) => (
            <button key={k} type="button" aria-pressed={tab === k} onClick={() => {
              setSearch('');
              props.onTab(k);
            }}>
              {k === 'cars' ? 'Cars' : 'Tracks'}
              {data ? ` ${data[k].length}` : ''}
            </button>
          ))}
        </div>
        <input
          type="search"
          className="search"
          placeholder={`Search ${tab}`}
          aria-label={`Search ${tab}`}
          value={search}
          onChange={(e) => setSearch(e.target.value)}
        />
        <PersonFilter value={person} onChange={setPerson} kind={tab} />
      </div>
      {!data ? (
        catalogue.error ? (
          <LoadError message={catalogue.error} retry={() => void catalogue.reload()} />
        ) : (
          <Loading what="the catalogue" />
        )
      ) : items.length === 0 ? (
        <Empty>{data[tab].length === 0 ? 'The catalogue is empty. It fills when Vroom Helper connects.' : `No ${tab} match.`}</Empty>
      ) : (
        <ul className="cards">
          {tab === 'cars'
            ? (list.visible as Car[]).map((car) => (
                <CarCard
                  key={entryKey(car)}
                  car={car}
                  ownerText={ownerText(car)}
                  online={anyOnline(car.owners, persons)}
                  added={props.counts[entryKey(car)] ?? 0}
                  draggable={props.draggable}
                  onAdd={props.onAddCar}
                />
              ))
            : (list.visible as Track[]).map((track) => (
                <TrackCard
                  key={entryKey(track)}
                  track={track}
                  ownerText={ownerText(track)}
                  online={anyOnline(track.owners, persons)}
                  chosen={props.trackKey === entryKey(track) ? props.layoutId : null}
                  draggable={props.draggable}
                  onAdd={props.onAddTrack}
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
    </>
  );
}
