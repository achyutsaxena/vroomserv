import { useState, type FormEvent } from 'react';
import { errorMessage } from '../api/client.ts';
import { api } from '../api/index.ts';
import type { Me } from '../api/types.ts';
import { PasswordForm } from '../components/PasswordForm.tsx';
import { Field, Logo } from '../components/ui.tsx';
import { useLook } from '../look.ts';

function Frame({ children }: { children: React.ReactNode }) {
  const { background } = useLook();
  return (
    <main
      className="signin"
      style={background ? ({ '--wallpaper': `url("${background}")` } as React.CSSProperties) : undefined}
    >
      <div className="side">
        <Logo className="signin-logo" />
        {children}
      </div>
    </main>
  );
}

export function SignIn({ onSignedIn }: { onSignedIn: (me: Me) => void }) {
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (!username.trim() || !password) {
      setError('Enter your username and password.');
      return;
    }
    setBusy(true);
    setError('');
    try {
      onSignedIn(await api.login(username.trim(), password));
    } catch (e) {
      setError(errorMessage(e));
      setBusy(false);
    }
  }

  return (
    <Frame>
      <h1>Sign in</h1>
      <form className="stack" onSubmit={submit} noValidate>
        <Field label="Username">
          <input name="username" autoComplete="username" autoCapitalize="none" value={username} onChange={(e) => setUsername(e.target.value)} />
        </Field>
        <Field label="Password">
          <input name="password" type="password" autoComplete="current-password" value={password} onChange={(e) => setPassword(e.target.value)} />
        </Field>
        {error && (
          <p className="problem" role="alert">
            {error}
          </p>
        )}
        <button type="submit" className="btn go wide" disabled={busy}>
          Sign in
        </button>
      </form>
      <p className="dim signin-help">Need an account? Ask your admin.</p>
    </Frame>
  );
}

export function ForcedPassword({ onDone, onSignOut }: { onDone: (me: Me) => void; onSignOut: () => void }) {
  return (
    <Frame>
      <h1>New password</h1>
      <p className="dim signin-note">Choose your own password to replace the temporary one.</p>
      <PasswordForm currentLabel="Temporary password" submitLabel="Save password" onDone={onDone} />
      <button type="button" className="link signin-help" onClick={onSignOut}>
        Sign out
      </button>
    </Frame>
  );
}
