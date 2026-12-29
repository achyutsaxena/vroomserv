import { useState } from 'react';
import { Link, useNavigate } from 'react-router';
import { errorMessage } from '../api/client.ts';
import { api } from '../api/index.ts';
import type { EventSummary } from '../api/types.ts';
import { Confirm } from '../components/Dialog.tsx';
import { DownloadLink } from '../components/DownloadLink.tsx';
import { Menu, type MenuItem } from '../components/Menu.tsx';
import { Empty, LoadError, Loading, Picture } from '../components/ui.tsx';
import { useGetReady } from '../components/useGetReady.ts';
import { useRaceActions } from '../components/useRaceActions.tsx';
import { modUrl } from '../lib/download.ts';
import { layoutPart, plural } from '../lib/format.ts';
import { outdatedText } from '../lib/library.ts';
import { useApp } from '../state/app.tsx';

const filters = ['All', 'Ready', 'Drafts', 'Mine'] as const;
type Filter = (typeof filters)[number];

/** What has changed or is still missing since the event was saved. */
function Notices({ event, onUseNew }: { event: EventSummary; onUseNew: () => void }) {
  const { people } = useApp();
  if (!event.waitingForFiles && !event.outdated.length && !event.different.length) return null;
  return (
    <div className="callouts">
      {event.waitingForFiles && <p className="callout">Race files are still arriving.</p>}
      {event.outdated.length > 0 && (
        <p className="callout">
          {outdatedText(event.outdated, people.data ?? [])}
          {event.canEdit && !event.running && event.state !== 'preparing' && event.outdated.some((o) => o.hasNew) && (
            <>
              {' '}
              <button type="button" className="link tan" onClick={onUseNew}>
                Use the new version
              </button>
            </>
          )}
        </p>
      )}
      {event.different.map((mod) => (
        <p className="callout" key={`${mod.kind}-${mod.id}`}>
          You have a different version of the {mod.name}.{' '}
          <DownloadLink className="tan" href={modUrl(mod.kind, mod.id, mod.version)} label={`Download the right ${mod.name}`}>
            Download the right one
          </DownloadLink>
        </p>
      ))}
    </div>
  );
}

export function Events() {
  const { events, me, notify } = useApp();
  const navigate = useNavigate();
  const actions = useRaceActions(() => navigate('/'));
  const getReady = useGetReady();
  const [filter, setFilter] = useState<Filter>('All');
  const [search, setSearch] = useState('');
  const [deleting, setDeleting] = useState<EventSummary | null>(null);

  const words = search.trim().toLowerCase();
  const shown = (events.data ?? []).filter(
    (e) =>
      (filter === 'All' ||
        (filter === 'Ready' && e.state === 'ready') ||
        (filter === 'Drafts' && e.state !== 'ready') ||
        (filter === 'Mine' && e.ownerName === me.username)) &&
      (!words || `${e.name} ${e.trackName}`.toLowerCase().includes(words)),
  );

  async function duplicate(event: EventSummary) {
    try {
      await api.duplicateEvent(event.id);
      await events.reload();
      notify(`Made a copy of ${event.name}.`);
    } catch (error) {
      notify(errorMessage(error), true);
    }
  }

  async function useNewVersions(event: EventSummary) {
    try {
      await api.useNewVersions(event.id);
      await events.reload();
    } catch (error) {
      notify(errorMessage(error), true);
    }
  }

  async function remove(event: EventSummary) {
    setDeleting(null);
    try {
      await api.deleteEvent(event.id);
      await events.reload();
      notify(`Deleted ${event.name}.`);
    } catch (error) {
      notify(errorMessage(error), true);
    }
  }

  function menuItems(e: EventSummary): MenuItem[] {
    const changeable = e.canEdit && !e.running && e.state !== 'preparing';
    return [
      ...(changeable ? [{ label: 'Edit', onSelect: () => navigate(`/create/${e.id}`) }] : []),
      { label: 'Duplicate', onSelect: () => void duplicate(e) },
      ...(changeable ? [{ label: 'Delete', danger: true, onSelect: () => setDeleting(e) }] : []),
    ];
  }

  function action(e: EventSummary) {
    if (e.running) {
      return (
        <button type="button" className="btn sm stop" onClick={actions.stop} disabled={actions.busy} aria-label={`Stop ${e.name}`}>
          Stop<span className="wide-only">&nbsp;race</span>
        </button>
      );
    }
    if (e.state === 'ready') {
      return (
        <button type="button" className="btn sm" onClick={() => actions.start(e.id)} disabled={actions.busy} aria-label={`Start ${e.name}`}>
          Start
        </button>
      );
    }
    // Getting ready happens by itself, so there is nothing to press.
    if (e.state === 'preparing' || e.waitingForFiles) return null;
    return (
      <button
        type="button"
        className="btn sm"
        onClick={() => void getReady(e.id)}
        aria-label={e.problem ? `Try getting ${e.name} ready again` : `Get ${e.name} ready`}
      >
        {e.problem ? 'Try again' : 'Get ready'}
      </button>
    );
  }

  function status(e: EventSummary): { text: string; tone: string } {
    if (e.running) return { text: 'Running', tone: 'Running' };
    if (e.state === 'ready') return { text: 'Ready', tone: 'Ready' };
    if (e.state === 'preparing') return { text: 'Getting ready', tone: 'Preparing' };
    return { text: 'Draft', tone: 'Draft' };
  }

  return (
    <div className="pg events-page">
      <div className="page-head">
        <h1>Events</h1>
        <input
          type="search"
          className="search events-search"
          placeholder="Search events"
          aria-label="Search events"
          value={search}
          onChange={(e) => setSearch(e.target.value)}
        />
        <Link className="btn go head-action" to="/create" aria-label="Create event">
          Create<span className="wide-only">&nbsp;event</span>
        </Link>
      </div>
      <div className="tabs filters" role="group" aria-label="Show events">
        {filters.map((f) => (
          <button key={f} type="button" aria-pressed={filter === f} onClick={() => setFilter(f)}>
            {f}
          </button>
        ))}
      </div>

      {!events.data ? (
        events.error ? <LoadError message={events.error} retry={() => void events.reload()} /> : <Loading what="events" />
      ) : shown.length === 0 ? (
        <Empty>{events.data.length === 0 ? 'No events yet. Create the first one.' : 'No events match.'}</Empty>
      ) : (
        <ul className="evs event-grid">
          {shown.map((e) => (
            <li className="ev" key={e.id}>
              <Picture className="pic" url={e.previewUrl}>
                <em className={`st ${status(e).tone}`}>{status(e).text}</em>
              </Picture>
              <div className="b">
                <h3>{e.name}</h3>
                <span className="dim meta">
                  {[e.trackName, layoutPart(e.trackName, e.layoutName)].filter(Boolean).join(' ')}, {plural(e.carCount, 'car')}, {plural(e.slots, 'slot')}
                </span>
                {e.problem && <p className="problem note">{e.problem}</p>}
                {e.note && <p className="tan note">{e.note}</p>}
                <Notices event={e} onUseNew={() => void useNewVersions(e)} />
                <div className="foot">
                  <span className="dim by">{e.imported ? 'Imported' : e.ownerName ? `By ${e.ownerName}` : ''}</span>
                  <span className="dim phone-state">{status(e).text}</span>
                  <Menu label="More" ariaLabel={`More for ${e.name}`} items={menuItems(e)} />
                  {action(e)}
                </div>
              </div>
            </li>
          ))}
        </ul>
      )}

      {deleting && (
        <Confirm
          title="Delete event?"
          message={`${deleting.name} will be deleted. This cannot be undone.`}
          action="Delete event"
          onConfirm={() => void remove(deleting)}
          onCancel={() => setDeleting(null)}
        />
      )}
      {actions.dialog}
    </div>
  );
}
