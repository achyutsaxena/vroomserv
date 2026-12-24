import { useState, type FormEvent } from 'react';
import { errorMessage } from '../api/client.ts';
import { api } from '../api/index.ts';
import type { Me } from '../api/types.ts';
import { Field } from './ui.tsx';

export function PasswordForm(props: {
  currentLabel: string;
  submitLabel: string;
  onDone: (me: Me) => void;
}) {
  const [current, setCurrent] = useState('');
  const [next, setNext] = useState('');
  const [repeat, setRepeat] = useState('');
  const [errors, setErrors] = useState<{ current?: string; next?: string; repeat?: string; form?: string }>({});
  const [busy, setBusy] = useState(false);

  async function submit(event: FormEvent) {
    event.preventDefault();
    const found: typeof errors = {};
    if (!current) found.current = 'Enter it.';
    if (next.length < 8) found.next = 'Use at least 8 characters.';
    else if (repeat !== next) found.repeat = 'The two passwords are different.';
    setErrors(found);
    if (Object.keys(found).length) return;
    setBusy(true);
    try {
      props.onDone(await api.changePassword(current, next));
    } catch (error) {
      setErrors({ form: errorMessage(error) });
      setBusy(false);
    }
  }

  return (
    <form className="stack" onSubmit={submit} noValidate>
      <Field label={props.currentLabel} error={errors.current}>
        <input type="password" autoComplete="current-password" value={current} onChange={(e) => setCurrent(e.target.value)} autoFocus />
      </Field>
      <Field label="New password" help="At least 8 characters." error={errors.next}>
        <input type="password" autoComplete="new-password" value={next} onChange={(e) => setNext(e.target.value)} />
      </Field>
      <Field label="New password again" error={errors.repeat}>
        <input type="password" autoComplete="new-password" value={repeat} onChange={(e) => setRepeat(e.target.value)} />
      </Field>
      {errors.form && (
        <p className="problem" role="alert">
          {errors.form}
        </p>
      )}
      <button type="submit" className="btn go wide" disabled={busy}>
        {props.submitLabel}
      </button>
    </form>
  );
}
