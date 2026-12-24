import { useDraggable } from '@dnd-kit/core';
import { memo, useMemo, useState } from 'react';
import type { Car, Track } from '../../api/types.ts';
import { Empty, LoadError, Loading, Thumb } from '../../components/ui.tsx';
import { useIncremental } from '../../components/useIncremental.ts';
import { layoutPart, plural } from '../../lib/format.ts';
import { useApp } from '../../state/app.tsx';

export type LibraryTab = 'cars' | 'tracks';

export function CarCardBody({ car }: { car: Car }) {
  return (
    <>
      <Thumb src={car.thumbUrl} />
      <span className="card-text">
        <span className="card-name">{car.name}</span>
        <span className={car.problem ? 'problem' : 'dim'}>{car.problem || plural(car.skinCount, 'skin')}</span>
      </span>
    </>
  );
}

export function TrackCardBody({ track }: { track: Track }) {
  return (
    <>
      <Thumb src={track.layouts[0]?.previewUrl} />
      <span className="card-text">
        <span className="card-name">{track.name}</span>
        <span className={track.layouts.length ? 'dim' : 'problem'}>
          {track.layouts.length ? plural(track.layouts.length, 'layout') : 'No layout that can be raced.'}
        </span>
      </span>
    </>
  );
}

const CarCard = memo(function CarCard(props: { car: Car; added: number; draggable: boolean; onAdd: (id: string) => void }) {
  const { car } = props;
  const drag = useDraggable({ id: `car:${car.id}`, disabled: !props.draggable || Boolean(car.problem) });
  return (
    <li ref={drag.setNodeRef} className={`card ${car.problem ? 'unusable' : ''} ${drag.isDragging ? 'lifted' : ''}`}>
      <button
        type="button"
        {...drag.listeners}
        disabled={Boolean(car.problem)}
        onClick={() => props.onAdd(car.id)}
        aria-label={car.problem ? `${car.name} cannot be used. ${car.problem}` : `Add ${car.name}`}
      >
        <CarCardBody car={car} />
      </button>
      {props.added > 0 && <span className="added">{props.added} added</span>}
    </li>
  );
});

const TrackCard = memo(function TrackCard(props: {
  track: Track;
  chosen: string | null;
  draggable: boolean;
  onAdd: (id: string, layoutId: string) => void;
}) {
  const { track, chosen } = props;
  const unusable = track.layouts.length === 0;
  const drag = useDraggable({ id: `track:${track.id}`, disabled: !props.draggable || unusable });
  return (
    <li
      ref={drag.setNodeRef}
      className={`card ${unusable ? 'unusable' : ''} ${chosen !== null ? 'chosen' : ''} ${drag.isDragging ? 'lifted' : ''}`}
    >
      <button
        type="button"
        {...drag.listeners}
        disabled={unusable}
        onClick={() => props.onAdd(track.id, track.layouts[0]?.id ?? '')}
        aria-label={unusable ? `${track.name} cannot be used. It has no layout that can be raced.` : `Use ${track.name}`}
      >
        <TrackCardBody track={track} />
      </button>
      {chosen !== null && <span className="added">Chosen</span>}
      {track.layouts.length > 1 && (
        <span className="layouts" role="group" aria-label={`${track.name} layouts`}>
          {track.layouts.map((l) => (
            <button key={l.id} type="button" aria-pressed={chosen === l.id} onClick={() => props.onAdd(track.id, l.id)}>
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
  counts: Record<string, number>;
  trackId: string;
  layoutId: string;
  onAddCar: (id: string) => void;
  onAddTrack: (id: string, layoutId: string) => void;
}) {
  const { catalogue } = useApp();
  const [search, setSearch] = useState('');
  const { tab } = props;
  const data = catalogue.data;

  const items = useMemo<(Car | Track)[]>(() => {
    const words = search.trim().toLowerCase().split(/\s+/);
    const all: (Car | Track)[] = tab === 'cars' ? (data?.cars ?? []) : (data?.tracks ?? []);
    return all
      .filter((i) => {
        const text = `${i.name} ${'brand' in i ? (i.brand ?? '') : ''} ${i.id}`.toLowerCase();
        return words.every((w) => text.includes(w));
      })
      .sort((a, b) => a.name.localeCompare(b.name));
  }, [data, tab, search]);
  const list = useIncremental(items, `${tab}:${search}`);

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
                <CarCard key={car.id} car={car} added={props.counts[car.id] ?? 0} draggable={props.draggable} onAdd={props.onAddCar} />
              ))
            : (list.visible as Track[]).map((track) => (
                <TrackCard
                  key={track.id}
                  track={track}
                  chosen={props.trackId === track.id ? props.layoutId : null}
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
