import { useEffect, useState } from 'react';
import { Link, useNavigate } from 'react-router';
import type { EventSummary, RaceStatus } from '../api/types.ts';
import { DownloadLink } from '../components/DownloadLink.tsx';
import { Dot, LoadError, Loading, Picture, Thumb } from '../components/ui.tsx';
import { useRaceActions } from '../components/useRaceActions.tsx';
import { formatDuration, remainingSeconds } from '../lib/countdown.ts';
import { copyText } from '../lib/copy.ts';
import { downloadUrl } from '../lib/download.ts';
import { layoutPart, plural, sessionNames } from '../lib/format.ts';
import { useApp } from '../state/app.tsx';

function TimeLeft({ secondsLeft, receivedAt }: { secondsLeft: number; receivedAt: number }) {
  const [now, setNow] = useState(Date.now);
  useEffect(() => {
    const timer = window.setInterval(() => setNow(Date.now()), 500);
    return () => window.clearInterval(timer);
  }, []);
  return <b className="clock">{formatDuration(remainingSeconds(secondsLeft, receivedAt, now))}</b>;
}

function Address({ address }: { address: string }) {
  const { notify } = useApp();
  return (
    <p className="address dim">
      Or join by address <span>{address}</span>
      <button
        type="button"
        className="link"
        aria-label="Copy the server address"
        onClick={async () => {
          if (await copyText(address)) notify('Address copied.');
          else notify('Could not copy. Select the address and copy it.', true);
        }}
      >
        Copy
      </button>
    </p>
  );
}

function Hero(props: { status: RaceStatus; receivedAt: number; actions: ReturnType<typeof useRaceActions> }) {
  const { status, actions } = props;
  const event = status.event;
  const image = event?.previewUrl ?? status.track?.previewUrl;
  const title = event?.trackName ?? status.track?.name ?? 'Race';
  const state = status.state;

  const stop = (
    <button type="button" className="btn stop" onClick={actions.stop} disabled={actions.busy}>
      Stop race
    </button>
  );

  const layout = layoutPart(title, event?.layoutName);

  return (
    <section className={`hero hero-${state}`} aria-label="Current race">
      <Picture className="hero-pic" url={state === 'stopped' ? null : image} />
      <i className="stripe green" />
      <i className="stripe tanned" />
      <div className="hero-text">
        {state === 'stopped' ? (
          <>
            <h1>
              No race
              <br />
              running
            </h1>
            <p className="hero-sub">Start a ready event below, or create one.</p>
            <div className="row hero-actions">
              <Link className="btn go" to="/create">
                Create event
              </Link>
            </div>
          </>
        ) : (
          <>
            <p className="tan hero-state" role="status">
              <Dot tone={state === 'running' ? 'on' : state === 'starting' ? 'wait' : 'bad'} />
              {state === 'running' ? 'Race running' : state === 'starting' ? 'Race starting' : 'Race crashed'}
            </p>
            <h1>
              {title}
              {layout && (
                <>
                  <br />
                  {layout}
                </>
              )}
            </h1>
            {event && <p className="hero-sub hero-name">{event.name}</p>}

            {state === 'running' && (
              <dl className="stats">
                <div>
                  <dt>drivers</dt>
                  <dd>
                    <b>
                      {status.driverCount} of {status.slots}
                    </b>
                  </dd>
                </div>
                {status.session && (
                  <div>
                    <dt>session</dt>
                    <dd>
                      <b>{sessionNames[status.session]}</b>
                    </dd>
                  </div>
                )}
                {status.secondsLeft != null && (
                  <div>
                    <dt>left</dt>
                    <dd>
                      <TimeLeft secondsLeft={status.secondsLeft} receivedAt={props.receivedAt} />
                    </dd>
                  </div>
                )}
                {status.raceLength && (
                  <div className="wide-only">
                    <dt>race</dt>
                    <dd>
                      <b>{status.raceLength}</b>
                    </dd>
                  </div>
                )}
              </dl>
            )}
            {state === 'starting' && <p className="hero-message">This takes a few seconds.</p>}
            {state === 'crashed' && (
              <p className="hero-message problem">{status.message || 'The race server stopped unexpectedly.'}</p>
            )}

            <div className="row hero-actions">
              {state === 'running' && status.joinUrl && (
                <a className="btn go join" href={status.joinUrl} aria-label="Join in Content Manager">
                  Join<span className="wide-only">&nbsp;in Content Manager</span>
                </a>
              )}
              {state === 'crashed' && event ? (
                <button type="button" className="btn go" onClick={() => actions.start(event.id)} disabled={actions.busy}>
                  Start again
                </button>
              ) : (
                state !== 'crashed' && stop
              )}
            </div>
            {state === 'running' && status.joinAddress && <Address address={status.joinAddress} />}
            {state === 'running' && status.hasPassword && <p className="dim">This race has a join password.</p>}
          </>
        )}
      </div>
    </section>
  );
}

function Mods({ status }: { status: RaceStatus }) {
  const { helper } = useApp();
  const event = status.event;
  const items = [
    ...(status.track
      ? [{
          kind: 'tracks' as const,
          item: status.track,
          name: [status.track.name, layoutPart(status.track.name, event?.layoutName)].filter(Boolean).join(' '),
          image: status.track.previewUrl,
          what: 'Track',
        }]
      : []),
    ...(status.cars ?? []).map((car) => ({
      kind: 'cars' as const,
      item: car,
      name: car.name,
      image: car.thumbUrl,
      what: 'Car',
    })),
  ];
  const anyMod = items.some((i) => !i.item.original);

  return (
    <section className="mods" aria-labelledby="mods-title">
      <div className="row spread">
        <h2 id="mods-title">Mods for this race</h2>
        {event && anyMod && (
          <DownloadLink className="btn sm" href={downloadUrl('events', event.id)} label="Download all mods for this race">
            Download all
          </DownloadLink>
        )}
      </div>
      {!helper.data?.connected && anyMod && (
        <p className="dim reason">Vroom Helper is off, so downloads are not available.</p>
      )}
      <ul className="list">
        {items.map((i) => (
          <li className="need" key={`${i.kind}-${i.item.id}`}>
            <Thumb src={i.image} />
            <div>
              <h3>{i.name}</h3>
              <span className="dim">{i.what}</span>
            </div>
            {i.item.original ? (
              <span className="dim own">You need to own this</span>
            ) : (
              <DownloadLink className="tan" href={downloadUrl(i.kind, i.item.id)} label={`Download ${i.name}`}>
                Download
              </DownloadLink>
            )}
          </li>
        ))}
      </ul>
    </section>
  );
}

function ReadyList({ ready, actions }: { ready: EventSummary[]; actions: ReturnType<typeof useRaceActions> }) {
  return (
    <ul className="evs ready">
      {ready.map((e) => (
        <li className="ev" key={e.id}>
          <Picture className="pic" url={e.previewUrl} />
          <div className="b">
            <h3>{e.name}</h3>
            <span className="dim meta">
              <span className="wide-only">{plural(e.carCount, 'car')}, </span>
              {plural(e.slots, 'slot')}
            </span>
            <div className="foot">
              <span className="dim by">{e.imported ? 'Imported' : e.ownerName ? `By ${e.ownerName}` : ''}</span>
              <button
                type="button"
                className="btn sm"
                aria-label={`Start ${e.name}`}
                onClick={() => actions.start(e.id)}
                disabled={actions.busy}
              >
                Start
              </button>
            </div>
          </div>
        </li>
      ))}
    </ul>
  );
}

export function Race() {
  const { race, events } = useApp();
  const navigate = useNavigate();
  const actions = useRaceActions(() => navigate('/'));
  const status = race.data;

  if (!status) {
    return race.error ? <LoadError message={race.error} retry={() => void race.reload()} /> : <Loading what="the race" />;
  }

  const busy = status.state !== 'stopped';
  const hasMods = busy && Boolean(status.track || status.cars?.length);
  const ready = (events.data ?? [])
    .filter((e) => e.state === 'ready' && !e.running && !(busy && e.id === status.event?.id))
    .slice(0, hasMods ? 3 : 6);

  return (
    <>
      <Hero status={status} receivedAt={race.receivedAt} actions={actions} />
      <div className={hasMods ? 'lower with-mods' : 'lower'}>
        {hasMods && <Mods status={status} />}
        <section aria-labelledby="ready-title" className="ready-section">
          <div className="row spread">
            <h2 id="ready-title">Ready to start</h2>
            <Link className="tan wide-only" to="/events">
              All events
            </Link>
          </div>
          {events.data ? (
            ready.length ? (
              <ReadyList ready={ready} actions={actions} />
            ) : (
              <p className="state dim">
                No events are ready. <Link className="tan" to="/events">See all events</Link>
              </p>
            )
          ) : events.error ? (
            <LoadError message={events.error} retry={() => void events.reload()} />
          ) : (
            <Loading what="events" />
          )}
        </section>
      </div>
      {actions.dialog}
    </>
  );
}
