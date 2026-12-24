import { useMemo, useState } from 'react';
import { DownloadLink } from '../components/DownloadLink.tsx';
import { Empty, LoadError, Loading, Thumb } from '../components/ui.tsx';
import { useIncremental } from '../components/useIncremental.ts';
import { downloadUrl } from '../lib/download.ts';
import { formatBytes, joinWords, plural } from '../lib/format.ts';
import { useApp } from '../state/app.tsx';

function CurrentRace() {
  const { race, helper } = useApp();
  const status = race.data;
  const event = status?.event;
  if (!status || !event || status.state === 'stopped') return null;

  const tracks = status.track && !status.track.original ? 1 : 0;
  const cars = (status.cars ?? []).filter((c) => !c.original).length;
  const what = joinWords([
    ...(tracks ? [plural(tracks, 'track')] : []),
    ...(cars ? [plural(cars, 'car')] : []),
  ]);
  const size = formatBytes(event.downloadBytes);

  return (
    <div className="box current">
      <p className="tan">For the current race</p>
      <h2>
        {event.name}
        {size && <span className="phone-only">, {size}</span>}
      </h2>
      {what ? (
        <>
          <p className="dim wide-only">{[what, size].filter(Boolean).join(', ')}</p>
          <DownloadLink className="btn go wide" href={downloadUrl('events', event.id)} label="Download all mods for this race">
            Download all
          </DownloadLink>
          {!helper.data?.connected && <p className="dim reason">Vroom Helper is off.</p>}
        </>
      ) : (
        <p className="dim">This race only uses original content.</p>
      )}
    </div>
  );
}

export function Downloads() {
  const { catalogue, helper } = useApp();
  const [kind, setKind] = useState<'cars' | 'tracks'>('cars');
  const [search, setSearch] = useState('');
  const data = catalogue.data;

  const items = useMemo(() => {
    const words = search.trim().toLowerCase();
    const all =
      kind === 'cars'
        ? (data?.cars ?? []).map((c) => ({ ...c, image: c.thumbUrl, text: `${c.name} ${c.brand ?? ''}` }))
        : (data?.tracks ?? []).map((t) => ({ ...t, image: t.layouts[0]?.previewUrl, text: t.name }));
    return all
      .filter((i) => !words || i.text.toLowerCase().includes(words))
      .sort(
        (a, b) =>
          Number(a.original) - Number(b.original) ||
          (a.original ? 0 : b.sizeBytes - a.sizeBytes) ||
          a.name.localeCompare(b.name),
      );
  }, [data, kind, search]);

  const list = useIncremental(items, `${kind}:${search}`);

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
          </div>
          {!helper.data?.connected && (
            <p className="dim reason">Vroom Helper is off, so downloads are not available. You can still look through the list.</p>
          )}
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
                <li className="need" key={i.id}>
                  <Thumb src={i.image} />
                  <div>
                    <h3>{i.name}</h3>
                    <span className="dim">
                      {i.original ? (
                        <>
                          <span className="wide-only">Original game or DLC</span>
                          <span className="phone-only">You need to own this</span>
                        </>
                      ) : (
                        formatBytes(i.sizeBytes)
                      )}
                    </span>
                  </div>
                  {i.original ? (
                    <span className="dim wide-only">You need to own this</span>
                  ) : (
                    <DownloadLink className="get" href={downloadUrl(kind, i.id)} label={`Download ${i.name}`}>
                      Download
                    </DownloadLink>
                  )}
                </li>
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
