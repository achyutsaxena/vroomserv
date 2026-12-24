import type { EventInput, SettingField, SettingGroup, Weather } from '../../api/types.ts';
import { Field } from '../../components/ui.tsx';
import { defaultSetting, type Errors } from '../../lib/eventForm.ts';
import { choicesFor, defaultWeather } from '../../lib/weather.ts';

interface Props {
  form: EventInput;
  usual: EventInput;
  schema: SettingGroup[];
  errors: Errors;
  change: (update: (form: EventInput) => EventInput) => void;
}

/** Number input that keeps the form holding a number. */
export function NumberInput(props: {
  value: number;
  onChange: (n: number) => void;
  min?: number;
  disabled?: boolean;
  invalid?: boolean;
}) {
  return (
    <input
      type="number"
      inputMode="numeric"
      min={props.min}
      disabled={props.disabled}
      aria-invalid={props.invalid || undefined}
      value={Number.isFinite(props.value) ? props.value : ''}
      onChange={(e) => props.onChange(e.target.value === '' ? Number.NaN : Number(e.target.value))}
    />
  );
}

function Toggle({ label, checked, onChange }: { label: string; checked: boolean; onChange: (v: boolean) => void }) {
  return (
    <label className="toggle">
      <input type="checkbox" checked={checked} onChange={(e) => onChange(e.target.checked)} />
      <span>{label}</span>
    </label>
  );
}

function Sessions({ form, errors, change }: Props) {
  const s = form.sessions;
  const set = <K extends keyof EventInput['sessions']>(key: K, patch: Partial<EventInput['sessions'][K]>) =>
    change((f) => ({ ...f, sessions: { ...f.sessions, [key]: { ...f.sessions[key], ...patch } } }));

  const timed = [
    ['booking', 'Booking'],
    ['practice', 'Practice'],
    ['qualify', 'Qualifying'],
  ] as const;

  return (
    <fieldset>
      <legend>Sessions</legend>
      {timed.map(([key, label]) => (
        <div className="session" key={key}>
          <Toggle label={label} checked={s[key].enabled} onChange={(enabled) => set(key, { enabled })} />
          <Field label={`${label} minutes`} error={errors[key]}>
            <NumberInput min={1} disabled={!s[key].enabled} invalid={Boolean(errors[key])} value={s[key].minutes} onChange={(minutes) => set(key, { minutes })} />
          </Field>
          {key !== 'booking' && (
            <Toggle label="Drivers can join" checked={s[key].open} onChange={(open) => set(key, { open })} />
          )}
        </div>
      ))}
      <div className="session">
        <Toggle label="Race" checked={s.race.enabled} onChange={(enabled) => set('race', { enabled })} />
        <Field label="Wait before the start, seconds">
          <NumberInput min={0} disabled={!s.race.enabled} value={s.race.waitSeconds} onChange={(waitSeconds) => set('race', { waitSeconds })} />
        </Field>
        <Toggle label="Drivers can join" checked={s.race.open} onChange={(open) => set('race', { open })} />
      </div>
      <p className="dim small">Booking replaces pick-up joining with a list of booked drivers.</p>
    </fieldset>
  );
}

const weatherNumbers: [keyof Weather, string][] = [
  ['ambient', 'Air temperature, °C'],
  ['road', 'Road above air, °C'],
  ['ambientVariation', 'Air variation, °C'],
  ['roadVariation', 'Road variation, °C'],
  ['windMin', 'Wind from, km/h'],
  ['windMax', 'Wind to, km/h'],
  ['windDirection', 'Wind direction, degrees'],
  ['windDirectionVariation', 'Direction variation, degrees'],
];

export function WeatherSelect({ weather, onChange }: { weather: Weather; onChange: (patch: Partial<Weather>) => void }) {
  const { selected, choices } = choicesFor(weather);
  return (
    <select
      value={selected}
      onChange={(e) => {
        const choice = choices.find((c) => c.value === e.target.value);
        if (choice) onChange({ graphics: choice.graphics, cspType: choice.cspType });
      }}
    >
      {choices.map((c) => (
        <option key={c.value} value={c.value}>
          {c.label}
        </option>
      ))}
    </select>
  );
}

function Weathers({ form, change }: Props) {
  const patch = (index: number, value: Partial<Weather>) =>
    change((f) => ({ ...f, weathers: f.weathers.map((w, i) => (i === index ? { ...w, ...value } : w)) }));

  return (
    <fieldset>
      <legend>Weather</legend>
      {form.weathers.length > 1 && <p className="dim small">The server picks one of these each time the sessions start over.</p>}
      {form.weathers.map((w, i) => (
        <div className="weather" key={i}>
          <div className="row spread">
            <h4>Weather {i + 1}</h4>
            {form.weathers.length > 1 && (
              <button
                type="button"
                className="link danger"
                aria-label={`Remove weather ${i + 1}`}
                onClick={() => change((f) => ({ ...f, weathers: f.weathers.filter((_, x) => x !== i) }))}
              >
                Remove
              </button>
            )}
          </div>
          <div className="f two">
            <Field label="Sky" className="full">
              <WeatherSelect weather={w} onChange={(value) => patch(i, value)} />
            </Field>
            {weatherNumbers.map(([key, label]) => (
              <Field key={key} label={label}>
                <NumberInput value={w[key] as number} onChange={(n) => patch(i, { [key]: Number.isNaN(n) ? 0 : n })} />
              </Field>
            ))}
          </div>
        </div>
      ))}
      <button
        type="button"
        className="btn sm"
        onClick={() => change((f) => ({ ...f, weathers: [...f.weathers, { ...(f.weathers.at(-1) ?? defaultWeather) }] }))}
      >
        Add weather
      </button>
    </fieldset>
  );
}

function Setting({ field, value, error, onChange }: { field: SettingField; value: string; error?: string; onChange: (v: string) => void }) {
  if (field.type === 'toggle') {
    return (
      <div className="setting full">
        <Toggle label={field.label} checked={value === '1' || value === 'true'} onChange={(v) => onChange(v ? '1' : '0')} />
        {field.help && <small className="dim">{field.help}</small>}
      </div>
    );
  }
  const label = field.unit ? `${field.label}, ${field.unit}` : field.label;
  const options = field.options ?? [];
  return (
    <Field label={label} help={field.help} error={error}>
      {field.type === 'select' ? (
        <select value={value} onChange={(e) => onChange(e.target.value)}>
          {!options.some((o) => o.value === value) && <option value={value}>{value || 'Not set'}</option>}
          {options.map((o) => (
            <option key={o.value} value={o.value}>
              {o.label}
            </option>
          ))}
        </select>
      ) : (
        <input
          type={field.type === 'secret' ? 'password' : field.type === 'number' ? 'number' : 'text'}
          autoComplete={field.type === 'secret' ? 'new-password' : 'off'}
          min={field.min ?? undefined}
          max={field.max ?? undefined}
          step={field.step ?? undefined}
          aria-invalid={error ? true : undefined}
          value={value}
          onChange={(e) => onChange(e.target.value)}
        />
      )}
    </Field>
  );
}

export function Advanced(props: Props) {
  const { form, usual, schema, errors, change } = props;
  return (
    <div className="advanced">
      <Sessions {...props} />
      <Weathers {...props} />
      <fieldset>
        <legend>Custom Shaders Patch</legend>
        <Toggle
          label="Drivers need Custom Shaders Patch"
          checked={form.csp.required}
          onChange={(required) => change((f) => ({ ...f, csp: { ...f.csp, required } }))}
        />
        <div className="f two">
          <Field label="Lowest build number" error={errors.csp}>
            <input
              type="number"
              inputMode="numeric"
              disabled={!form.csp.required}
              aria-invalid={errors.csp ? true : undefined}
              value={Number.isFinite(form.csp.minVersion) ? form.csp.minVersion : ''}
              onChange={(e) => {
                const minVersion = e.target.value === '' ? Number.NaN : Number(e.target.value);
                change((f) => ({ ...f, csp: { ...f.csp, minVersion } }));
              }}
            />
          </Field>
        </div>
      </fieldset>
      {schema.map((group) => (
        <fieldset key={group.title}>
          <legend>{group.title}</legend>
          <div className="f two">
            {group.fields.map((field) => (
              <Setting
                key={field.key}
                field={field}
                error={errors[field.key]}
                value={form.settings[field.key] ?? usual.settings[field.key] ?? defaultSetting(field.default)}
                onChange={(v) => change((f) => ({ ...f, settings: { ...f.settings, [field.key]: v } }))}
              />
            ))}
          </div>
        </fieldset>
      ))}
    </div>
  );
}
