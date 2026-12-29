import {
  DndContext, DragOverlay, MouseSensor, pointerWithin, TouchSensor, useSensor, useSensors,
  type DragEndEvent,
} from '@dnd-kit/core';
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useBlocker, useNavigate, useParams } from 'react-router';
import { errorMessage } from '../../api/client.ts';
import { api } from '../../api/index.ts';
import type { Car, EventDetail, EventInput, SettingGroup, Track } from '../../api/types.ts';
import { Confirm, Dialog } from '../../components/Dialog.tsx';
import { LoadError, Loading } from '../../components/ui.tsx';
import { useMediaQuery } from '../../components/useMediaQuery.ts';
import {
  addCar, changedSettings, replacesVersion, savedContent, toEventInput, validate,
} from '../../lib/eventForm.ts';
import { plural } from '../../lib/format.ts';
import {
  anyOnline, entryKey, findEntry, nameList, offlineNote, ownerNames, severalVersions, versionLabel,
} from '../../lib/library.ts';
import { defaultWeather } from '../../lib/weather.ts';
import { useApp } from '../../state/app.tsx';
import { Advanced } from './Advanced.tsx';
import { CarCardBody, Library, TrackCardBody, type LibraryTab } from './Library.tsx';
import { CarDrop, CarPicks, CommonFields, DropSheet, TrackPanel } from './Sheet.tsx';
import { SkinDialog } from './SkinDialog.tsx';

interface Loaded {
  input: EventInput;
  usual: EventInput;
  schema: SettingGroup[];
  detail?: EventDetail;
}

const withWeather = (input: EventInput): EventInput =>
  input.weathers.length ? input : { ...input, weathers: [{ ...defaultWeather }] };

export function Create() {
  const { id } = useParams();
  const [loaded, setLoaded] = useState<Loaded>();
  const [error, setError] = useState('');
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    let current = true;
    setError('');
    setLoaded(undefined);
    Promise.all([api.newEvent(), api.settingsSchema(), id ? api.event(Number(id)) : Promise.resolve(undefined)]).then(
      ([usual, schema, detail]) => {
        if (current) setLoaded({ usual, schema, detail, input: withWeather(detail?.input ?? usual) });
      },
      (e: unknown) => current && setError(errorMessage(e)),
    );
    return () => {
      current = false;
    };
  }, [id, attempt]);

  if (error) return <LoadError message={error} retry={() => setAttempt((a) => a + 1)} />;
  if (!loaded) return <Loading what="the event" />;
  const detail = loaded.detail;
  if (detail && (!detail.canEdit || detail.running || detail.state === 'preparing')) {
    return (
      <p className="state">
        {detail.canEdit
          ? `${detail.name} cannot be changed while it is running or getting ready.`
          : `Only the owner or the admin can change ${detail.name}. You can duplicate it on the Events screen.`}
      </p>
    );
  }
  return <Editor key={id ?? 'new'} eventId={detail?.id} loaded={loaded} />;
}

function Editor({ eventId, loaded }: { eventId?: number; loaded: Loaded }) {
  const { catalogue, people, me, events, notify } = useApp();
  const navigate = useNavigate();
  const { usual, schema, detail } = loaded;
  const [form, setForm] = useState(loaded.input);
  const [baseline, setBaseline] = useState(() => JSON.stringify(loaded.input));
  const [submitted, setSubmitted] = useState(false);
  const [saving, setSaving] = useState(false);
  const [advanced, setAdvanced] = useState(false);
  const [tab, setTab] = useState<LibraryTab>('cars');
  const [library, setLibrary] = useState(false);
  const [skinsFor, setSkinsFor] = useState<string>();
  const [dragging, setDragging] = useState<string>();
  const sheet = useRef<HTMLFormElement>(null);
  const allowLeave = useRef(false);
  const compact = useMediaQuery('(max-width: 899px)');

  const cars = useMemo(() => catalogue.data?.cars ?? [], [catalogue.data]);
  const tracks = useMemo(() => catalogue.data?.tracks ?? [], [catalogue.data]);
  const persons = people.data ?? [];
  // The entry a saved id and version stand for. A version nobody has any more has none.
  const track = findEntry(tracks, form.trackId, form.trackVersion, me.id);
  const picked = form.cars.map((c) => findEntry(cars, c.carId, c.version, me.id));
  const formRef = useRef(form);
  formRef.current = form;

  const errors = submitted ? validate(form, tracks, cars, schema, detail) : {};
  const dirty = JSON.stringify(form) !== baseline;
  const { slots } = savedContent(form, detail);
  const changed = changedSettings(form, usual, schema);
  const counts = useMemo(
    () =>
      Object.fromEntries(
        form.cars.flatMap((c) => {
          const entry = findEntry(cars, c.carId, c.version, me.id);
          return entry ? [[entryKey(entry), c.count]] : [];
        }),
      ),
    [form.cars, cars, me.id],
  );
  const skinCar = form.cars.find((c) => c.carId === skinsFor);

  const away = offlineNote(
    [
      ...(track && !track.original ? [{ label: track.name, owners: track.owners }] : []),
      ...picked.flatMap((c) => (c && !c.original ? [{ label: c.brand || c.name, owners: c.owners }] : [])),
    ],
    persons,
  );

  const blocker = useBlocker(useCallback(() => dirty && !allowLeave.current, [dirty]));
  useEffect(() => {
    if (!dirty) return;
    const warn = (e: BeforeUnloadEvent) => e.preventDefault();
    window.addEventListener('beforeunload', warn);
    return () => window.removeEventListener('beforeunload', warn);
  }, [dirty]);

  const change = useCallback((update: (f: EventInput) => EventInput) => setForm(update), []);
  // Says so when the chosen version takes the place of another one of the same id.
  const sayReplaced = useCallback(
    (entry: Car | Track, list: (Car | Track)[]) => {
      const label = versionLabel(entry, severalVersions(list), people.data ?? []) || 'the new version';
      notify(`An event can hold one version of each. Now using ${label} of ${entry.name}.`);
    },
    [notify, people.data],
  );
  const onAddCar = useCallback(
    (car: Car) => {
      if (replacesVersion(formRef.current, car.id, car.version)) sayReplaced(car, cars);
      setForm((f) => addCar(f, car.id, car.version));
    },
    [cars, sayReplaced],
  );
  const onAddTrack = useCallback(
    (chosen: Track, layoutId: string) => {
      const { trackId, trackVersion } = formRef.current;
      if (trackId === chosen.id && trackVersion != null && trackVersion !== chosen.version) sayReplaced(chosen, tracks);
      setForm((f) => ({ ...f, trackId: chosen.id, trackVersion: chosen.version, layoutId }));
      setLibrary(false);
    },
    [tracks, sayReplaced],
  );

  const sensors = useSensors(
    useSensor(MouseSensor, { activationConstraint: { distance: 8 } }),
    useSensor(TouchSensor, { activationConstraint: { delay: 250, tolerance: 8 } }),
  );

  function dropped(event: DragEndEvent) {
    setDragging(undefined);
    if (event.over?.id !== 'sheet') return;
    const id = String(event.active.id);
    const car = cars.find((c) => `car:${entryKey(c)}` === id);
    const dropTrack = tracks.find((t) => `track:${entryKey(t)}` === id);
    if (car) onAddCar(car);
    else if (dropTrack) onAddTrack(dropTrack, dropTrack.layouts[0]?.id ?? '');
  }

  function openLibrary(which: LibraryTab) {
    setTab(which);
    if (compact) setLibrary(true);
    else {
      window.scrollTo({ top: 0, behavior: 'smooth' });
      document.querySelector<HTMLInputElement>('.lib input[type=search]')?.focus({ preventScroll: true });
    }
  }

  async function save(prepare: boolean) {
    setSubmitted(true);
    const found = validate(form, tracks, cars, schema, detail);
    if (Object.keys(found).length) {
      if (schema.some((g) => g.fields.some((f) => found[f.key])) || found.booking || found.csp) setAdvanced(true);
      notify(Object.values(found)[0] ?? 'Check the event.', true);
      requestAnimationFrame(() => {
        const first = sheet.current?.querySelector<HTMLElement>('input[aria-invalid="true"], button[aria-invalid="true"], .invalid input');
        first?.scrollIntoView({ block: 'center' });
        first?.focus({ preventScroll: true });
      });
      return;
    }
    setSaving(true);
    const body = toEventInput(form);
    try {
      const saved = eventId !== undefined ? await api.updateEvent(eventId, body, prepare) : await api.createEvent(body, prepare);
      allowLeave.current = true;
      setBaseline(JSON.stringify(form));
      // With prepare, the card on Events shows the progress.
      if (!prepare) notify(`Saved ${saved.name}.`);
      await events.reload();
      navigate('/events');
    } catch (error) {
      notify(errorMessage(error), true);
      setSaving(false);
    }
  }

  const libraryProps = {
    tab,
    onTab: setTab,
    counts,
    trackKey: track ? entryKey(track) : '',
    layoutId: form.layoutId,
    onAddCar,
    onAddTrack,
  };

  const draggedCar = cars.find((c) => `car:${entryKey(c)}` === dragging);
  const draggedTrack = tracks.find((t) => `track:${entryKey(t)}` === dragging);
  const cardOwner = (entry: Car | Track, list: (Car | Track)[]) => ({
    text: versionLabel(entry, severalVersions(list), persons) || nameList(ownerNames(entry.owners, persons)),
    online: anyOnline(entry.owners, persons),
  });

  return (
    <DndContext
      sensors={sensors}
      collisionDetection={pointerWithin}
      // Scrolling the library while dragging would move the cards out from under the pointer.
      autoScroll={false}
      onDragStart={(e) => setDragging(String(e.active.id))}
      onDragEnd={dropped}
      onDragCancel={() => setDragging(undefined)}
    >
      <div className="make">
        <h1 className="sr-only">{eventId !== undefined ? 'Edit event' : 'Create event'}</h1>
        {!compact && (
          <section className="lib" aria-label="Catalogue">
            <Library {...libraryProps} draggable />
          </section>
        )}
        <DropSheet>
          <form ref={sheet} noValidate onSubmit={(e) => e.preventDefault()}>
            <div className="field-block">
              <input
                className="event-name"
                aria-label="Event name"
                placeholder="Event name"
                maxLength={80}
                aria-invalid={errors.name ? true : undefined}
                value={form.name}
                onChange={(e) => change((f) => ({ ...f, name: e.target.value }))}
              />
              {errors.name && (
                <p className="problem small" role="alert">
                  {errors.name}
                </p>
              )}
            </div>
            <TrackPanel
              form={form}
              track={track ?? findEntry(tracks, form.trackId)}
              owners={track ? nameList(ownerNames(track.owners, persons)) : ''}
              fallbackName={detail?.input.trackId === form.trackId ? detail.trackName : undefined}
              error={errors.track}
              change={change}
              onChoose={() => openLibrary('tracks')}
            />
            <div className="field-block">
              <CarPicks
                cars={form.cars}
                catalogue={cars}
                entries={picked}
                people={persons}
                names={detail?.carNames ?? {}}
                change={change}
                onSkins={setSkinsFor}
              />
              <CarDrop onAdd={() => openLibrary('cars')} dragging={Boolean(dragging?.startsWith('car:'))} />
              {errors.cars && (
                <p className="problem small" role="alert">
                  {errors.cars}
                </p>
              )}
            </div>
            {away && (
              <p className="callout" role="status">
                {away}
              </p>
            )}
            <CommonFields form={form} errors={errors} change={change} />
            <div className="advanced-toggle">
              <button type="button" aria-expanded={advanced} onClick={() => setAdvanced(!advanced)}>
                <h3>Advanced settings</h3>
                <span className="dim">
                  {changed ? (
                    `${changed} changed`
                  ) : (
                    <>
                      <span className="wide-only">Using your usual values</span>
                      <span className="phone-only">Usual values</span>
                    </>
                  )}
                </span>
              </button>
            </div>
            {advanced && <Advanced form={form} usual={usual} schema={schema} errors={errors} change={change} />}
            <div className="sheet-foot">
              <span className="slots wide-only">
                <b>{slots}</b> <span className="dim">{slots === 1 ? 'slot' : 'slots'}</span>
              </span>
              <span className="row foot-actions">
                <button type="button" className="btn" onClick={() => void save(false)} disabled={saving}>
                  Save draft
                </button>
                <button type="button" className="btn go" onClick={() => void save(true)} disabled={saving}>
                  {eventId !== undefined ? 'Save changes' : 'Create event'}
                </button>
              </span>
            </div>
          </form>
        </DropSheet>
      </div>

      <DragOverlay dropAnimation={null}>
        {draggedCar && (
          <div className="card drag-card">
            <div>
              <CarCardBody car={draggedCar} owner={cardOwner(draggedCar, cars)} />
            </div>
          </div>
        )}
        {draggedTrack && (
          <div className="card drag-card">
            <div>
              <TrackCardBody track={draggedTrack} owner={cardOwner(draggedTrack, tracks)} />
            </div>
          </div>
        )}
      </DragOverlay>

      {library && compact && (
        <Dialog title={tab === 'cars' ? 'Add cars' : 'Choose a track'} onClose={() => setLibrary(false)} className="full-screen">
          <Library {...libraryProps} draggable={false} />
          <div className="library-done">
            <span className="dim" role="status">
              {plural(slots, 'slot')}
            </span>
            <button type="button" className="btn go" onClick={() => setLibrary(false)}>
              Done
            </button>
          </div>
        </Dialog>
      )}
      {skinCar && (
        <SkinDialog
          name={cars.find((c) => c.id === skinCar.carId)?.name ?? skinCar.carId}
          car={skinCar}
          onChange={(skins) => change((f) => ({ ...f, cars: f.cars.map((c) => (c.carId === skinsFor ? { ...c, skins } : c)) }))}
          onClose={() => setSkinsFor(undefined)}
        />
      )}
      {blocker.state === 'blocked' && (
        <Confirm
          title="Leave without saving?"
          message="Your changes to this event will be lost."
          action="Leave"
          onConfirm={() => blocker.proceed()}
          onCancel={() => blocker.reset()}
        />
      )}
    </DndContext>
  );
}
