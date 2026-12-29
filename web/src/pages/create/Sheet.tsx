import { useDroppable } from '@dnd-kit/core';
import type { ReactNode } from 'react';
import type { Car, EventCar, EventInput, Person, Track } from '../../api/types.ts';
import { layoutPart } from '../../lib/format.ts';
import { nameList, ownerNames } from '../../lib/library.ts';
import { Outline, Picture, Thumb } from '../../components/ui.tsx';
import { findLayout, normaliseTime, setCount, type Errors } from '../../lib/eventForm.ts';
import { defaultWeather } from '../../lib/weather.ts';
import { NumberInput, WeatherSelect } from './Advanced.tsx';

type Change = (update: (form: EventInput) => EventInput) => void;

export function TrackPanel(props: {
  form: EventInput;
  track?: Track;
  /** Who has the chosen version. Empty when nobody does. */
  owners: string;
  fallbackName?: string;
  error?: string;
  change: Change;
  onChoose: () => void;
}) {
  const { form, track, owners } = props;

  if (!form.trackId) {
    return (
      <div className="field-block">
        <button type="button" className="drop track-drop" onClick={props.onChoose} aria-invalid={props.error ? true : undefined}>
          <span className="drag-only">Drop a track here, or choose one</span>
          <span className="tap-only">Choose a track</span>
        </button>
        {props.error && (
          <p className="problem small" role="alert">
            {props.error}
          </p>
        )}
      </div>
    );
  }

  const layout = findLayout(track, form.layoutId);
  const name = track?.name ?? props.fallbackName ?? form.trackId;
  const shortName = (full: string) => layoutPart(name, full) || full;
  const layoutText = layout?.name && shortName(layout.name);
  const layoutLabel = layoutText && (/layout$/i.test(layoutText) ? layoutText : `${layoutText} layout`);

  return (
    <div className="field-block">
      <Picture className="trk" url={layout?.previewUrl}>
        {layout?.outlineUrl && <Outline url={layout.outlineUrl} />}
        <div className="trk-text">
          <h3>{name}</h3>
          {track && track.layouts.length > 1 ? (
            <select
              aria-label="Layout"
              value={layout?.id}
              onChange={(e) => props.change((f) => ({ ...f, layoutId: e.target.value }))}
            >
              {track.layouts.map((l) => (
                <option key={l.id} value={l.id}>
                  {shortName(l.name)}
                </option>
              ))}
            </select>
          ) : (
            <span className="dim">
              {[layoutLabel, owners && `${layoutLabel ? 'from' : 'From'} ${owners}`].filter(Boolean).join(', ')}
            </span>
          )}
          {track && track.layouts.length > 1 && owners && <span className="dim trk-from">From {owners}</span>}
        </div>
        <button type="button" className="btn sm" onClick={props.onChoose} aria-label="Change track">
          Change
        </button>
      </Picture>
      {props.error && (
        <p className="problem small" role="alert">
          {props.error}
        </p>
      )}
    </div>
  );
}

export function CarPicks(props: {
  cars: EventCar[];
  catalogue: Car[];
  /** The catalogue entry of each pick, in the same order. */
  entries: (Car | undefined)[];
  people: Person[];
  names: Record<string, string>;
  change: Change;
  onSkins: (carId: string) => void;
}) {
  return (
    <ul className="picks">
      {props.cars.map((pick, index) => {
        const entry = props.entries[index];
        // A version nobody has any more still shows the car's name and picture.
        const car = entry ?? props.catalogue.find((c) => c.id === pick.carId);
        const owners = entry ? nameList(ownerNames(entry.owners, props.people)) : '';
        const name = car?.name ?? props.names[pick.carId] ?? pick.carId;
        const chosen = pick.skins.filter(Boolean).length;
        const missing = !car && props.catalogue.length > 0;
        return (
          <li className="pick" key={pick.carId}>
            <Thumb src={car?.thumbUrl} />
            <div>
              <h3>{name}</h3>
              {car?.problem || missing ? (
                <span className="problem">{car?.problem ?? 'Not in the catalogue any more.'}</span>
              ) : (
                <button type="button" className="link tan" onClick={() => props.onSkins(pick.carId)} aria-label={`Choose skins for ${name}`}>
                  {chosen ? `${chosen} of ${pick.count} skins chosen` : 'Choose skins'}
                </button>
              )}
              {owners && <span className="dim"> from {owners}</span>}
            </div>
            <span className="step" role="group" aria-label={`Number of ${name}`}>
              <button
                type="button"
                aria-label={pick.count === 1 ? `Remove ${name}` : `One fewer ${name}`}
                onClick={() => props.change((f) => setCount(f, pick.carId, pick.count - 1))}
              >
                −
              </button>
              <b aria-live="polite">{pick.count}</b>
              <button
                type="button"
                aria-label={`One more ${name}`}
                onClick={() => props.change((f) => setCount(f, pick.carId, pick.count + 1))}
              >
                +
              </button>
            </span>
          </li>
        );
      })}
    </ul>
  );
}

export function CarDrop({ onAdd, dragging }: { onAdd: () => void; dragging: boolean }) {
  return (
    <>
      <div className={`drop drag-only ${dragging ? 'ready' : ''}`}>Drop a car here</div>
      <button type="button" className="drop add-car tap-only" onClick={onAdd}>
        Add a car
      </button>
    </>
  );
}

/** Wraps the whole sheet, so a card can be dropped anywhere on it. */
export function DropSheet({ children }: { children: ReactNode }) {
  const { setNodeRef, isOver } = useDroppable({ id: 'sheet' });
  return (
    <div ref={setNodeRef} className={`sheet ${isOver ? 'over' : ''}`}>
      {children}
    </div>
  );
}

function Box({ label, unit, error, children }: { label: string; unit?: ReactNode; error?: string; children: ReactNode }) {
  return (
    <div className={`field ${error ? 'invalid' : ''}`}>
      <label>
        <span>{label}</span>
        {children}
      </label>
      {unit}
      {error && (
        <small className="problem" role="alert">
          {error}
        </small>
      )}
    </div>
  );
}

/** The six common settings. Clearing a session's length turns it off. */
export function CommonFields({ form, errors, change }: { form: EventInput; errors: Errors; change: Change }) {
  const { race } = form.sessions;
  const weather = form.weathers[0] ?? defaultWeather;

  const minutes = (key: 'practice' | 'qualify', label: string) => {
    const session = form.sessions[key];
    return (
      <Box label={label} error={errors[key]} unit={session.enabled && <em className="unit">min</em>}>
        <input
          type="number"
          inputMode="numeric"
          min={1}
          placeholder="Off"
          aria-invalid={errors[key] ? true : undefined}
          className={`short len-${String(session.minutes).length}`}
          value={session.enabled && session.minutes > 0 ? session.minutes : ''}
          onChange={(e) => {
            const n = Math.max(0, Math.trunc(Number(e.target.value)));
            change((f) => ({
              ...f,
              sessions: { ...f.sessions, [key]: { ...f.sessions[key], enabled: n > 0, minutes: n || f.sessions[key].minutes } },
            }));
          }}
        />
      </Box>
    );
  };

  const length = race.mode === 'laps' ? race.laps : race.minutes;
  const setRace = (patch: Partial<EventInput['sessions']['race']>) =>
    change((f) => ({ ...f, sessions: { ...f.sessions, race: { ...f.sessions.race, ...patch } } }));
  const setWeather = (patch: Partial<typeof weather>) =>
    change((f) => ({ ...f, weathers: [{ ...(f.weathers[0] ?? defaultWeather), ...patch }, ...f.weathers.slice(1)] }));

  return (
    <div className="f common">
      {minutes('practice', 'Practice')}
      {minutes('qualify', 'Qualifying')}
      <Box
        label="Race"
        error={errors.race}
        unit={
          race.enabled && (
            <select
              className="unit"
              aria-label="Race length in"
              value={race.mode}
              onChange={(e) => setRace({ mode: e.target.value === 'time' ? 'time' : 'laps' })}
            >
              <option value="laps">laps</option>
              <option value="time">min</option>
            </select>
          )
        }
      >
        <input
          type="number"
          inputMode="numeric"
          min={1}
          placeholder="Off"
          aria-invalid={errors.race ? true : undefined}
          className={`short len-${String(length).length}`}
          value={race.enabled && length > 0 ? length : ''}
          onChange={(e) => {
            const n = Math.max(0, Math.trunc(Number(e.target.value)));
            setRace({ enabled: n > 0, ...(n > 0 ? (race.mode === 'laps' ? { laps: n } : { minutes: n }) : {}) });
          }}
        />
      </Box>
      <Box label="Weather" unit={form.weathers.length > 1 && <small className="dim">and {form.weathers.length - 1} more in Advanced</small>}>
        <WeatherSelect weather={weather} onChange={setWeather} />
      </Box>
      <Box label="Time of day" error={errors.timeOfDay}>
        <input
          type="text"
          inputMode="numeric"
          placeholder="14:00"
          maxLength={5}
          onBlur={(e) => {
            const time = normaliseTime(e.target.value);
            if (time) change((f) => ({ ...f, timeOfDay: time }));
          }}
          aria-invalid={errors.timeOfDay ? true : undefined}
          value={form.timeOfDay}
          onChange={(e) => change((f) => ({ ...f, timeOfDay: e.target.value }))}
        />
      </Box>
      <Box label="Air temperature" unit={<em className="unit degrees">°C</em>}>
        <span className={`short-wrap len-${String(weather.ambient).length}`}>
          <NumberInput value={weather.ambient} onChange={(n) => setWeather({ ambient: Number.isNaN(n) ? 0 : n })} />
        </span>
      </Box>
      {errors.sessions && (
        <p className="problem small full" role="alert">
          {errors.sessions}
        </p>
      )}
    </div>
  );
}
