import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { errorMessage } from '../api/client.ts';
import { api } from '../api/index.ts';
import type { User } from '../api/types.ts';
import { Confirm, Dialog } from '../components/Dialog.tsx';
import { Dot, Empty, Field, LoadError, Loading } from '../components/ui.tsx';
import { copyText } from '../lib/copy.ts';
import { formatActivityTime, formatLastSeen, plural } from '../lib/format.ts';
import { useApp } from '../state/app.tsx';
import { useResource } from '../state/useResource.ts';
import { Branding } from './admin/Branding.tsx';

type Open =
  | { kind: 'add' }
  | { kind: 'password'; username: string; password: string }
  | { kind: 'manage'; user: User }
  | { kind: 'reset'; user: User }
  | { kind: 'remove'; user: User }
  | { kind: 'disconnect'; user: User };

function CopyButton({ text, label }: { text: string; label: string }) {
  const [result, setResult] = useState('');
  return (
    <>
      <button
        type="button"
        className="btn sm"
        aria-label={label}
        onClick={async (e) => {
          const container = e.currentTarget.closest('dialog') ?? document.body;
          setResult((await copyText(text, container)) ? 'Copied' : 'Select it and copy it yourself');
        }}
      >
        Copy
      </button>
      <span className="dim" role="status">
        {result}
      </span>
    </>
  );
}

function AddAccount({ onAdded, onClose }: { onAdded: (username: string, password: string) => void; onClose: () => void }) {
  const [username, setUsername] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (!username.trim()) return setError('Enter a username.');
    setBusy(true);
    try {
      const result = await api.addUser(username.trim());
      onAdded(result.user.username, result.temporaryPassword);
    } catch (e) {
      setError(errorMessage(e));
      setBusy(false);
    }
  }

  return (
    <Dialog title="Add account" onClose={onClose}>
      <form className="stack" onSubmit={submit} noValidate>
        <Field label="Username" error={error}>
          <input autoFocus autoComplete="off" autoCapitalize="none" value={username} onChange={(e) => setUsername(e.target.value)} />
        </Field>
        <div className="actions">
          <button type="button" className="btn" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="btn go" disabled={busy}>
            Add account
          </button>
        </div>
      </form>
    </Dialog>
  );
}

/** "Sharing 321 cars, 75 tracks", or the same with "offline" while the PC is not connected. */
function Sharing({ user }: { user: User }) {
  const { sharing } = user;
  if (!sharing) return <span className="sharing dim">Not sharing</span>;
  const contents = `${plural(sharing.carCount, 'car')}, ${plural(sharing.trackCount, 'track')}`;
  return (
    <span className="sharing dim">
      <Dot tone={sharing.connected ? 'on' : 'off'} />
      {sharing.connected ? `Sharing ${contents}` : `${contents}, offline`}
    </span>
  );
}

export function Admin() {
  const { changes, notify } = useApp();
  const users = useResource(api.users);
  const raceServer = useResource(api.raceServer);
  const activity = useResource(api.activity);
  const [open, setOpen] = useState<Open | null>(null);
  const [busy, setBusy] = useState(false);
  const [tab, setTab] = useState<'accounts' | 'branding'>('accounts');

  const { reload: reloadUsers } = users;
  const { reload: reloadActivity } = activity;
  const { reload: reloadRaceServer } = raceServer;
  const refresh = useCallback(() => {
    void reloadUsers();
    void reloadActivity();
    void reloadRaceServer();
  }, [reloadUsers, reloadActivity, reloadRaceServer]);

  useEffect(() => {
    refresh();
  }, [refresh, changes]);

  async function run(work: () => Promise<void>) {
    setBusy(true);
    try {
      await work();
      refresh();
    } catch (error) {
      notify(errorMessage(error), true);
      setOpen(null);
    } finally {
      setBusy(false);
    }
  }

  const reset = (user: User) =>
    run(async () => {
      const result = await api.resetPassword(user.id);
      setOpen({ kind: 'password', username: user.username, password: result.temporaryPassword });
    });

  const remove = (user: User) =>
    run(async () => {
      await api.removeUser(user.id);
      setOpen(null);
      notify(`Removed ${user.username}.`);
    });

  const disconnect = (user: User) =>
    run(async () => {
      await api.disconnectUser(user.id);
      setOpen(null);
    });

  const userNote = (u: User) =>
    u.temporaryPasswordPending ? 'Temporary password not used yet' : u.online ? 'Online now' : formatLastSeen(u.lastSeen);
  const close = () => setOpen(null);
  const addButton = (className: string) => (
    <button type="button" className={`btn go ${className}`} onClick={() => setOpen({ kind: 'add' })}>
      Add account
    </button>
  );

  return (
    <div className="pg admin">
      <div className="page-head">
        <h1>Admin</h1>
        {tab === 'accounts' && addButton('sm phone-only head-action')}
      </div>
      <div className="tabs admin-tabs" role="group" aria-label="Admin sections">
        <button type="button" aria-pressed={tab === 'accounts'} onClick={() => setTab('accounts')}>
          Accounts
        </button>
        <button type="button" aria-pressed={tab === 'branding'} onClick={() => setTab('branding')}>
          Branding
        </button>
      </div>
      {tab === 'branding' ? (
        <Branding />
      ) : (
      <div className="cols">
        <section aria-labelledby="accounts-title">
          <div className="row spread wide-only">
            <h2 id="accounts-title">Accounts</h2>
            {addButton('')}
          </div>
          {!users.data ? (
            users.error ? <LoadError message={users.error} retry={() => void users.reload()} /> : <Loading what="accounts" />
          ) : (
            <ul className="list accounts">
              {users.data.map((u) => (
                <li className="need account" key={u.id}>
                  <div>
                    <h3>{u.username}</h3>
                    <span className="dim">{userNote(u)}</span>
                    <span className="phone-only sharing-phone">
                      <Sharing user={u} />
                    </span>
                  </div>
                  <span className="wide-only sharing-cell">
                    <Sharing user={u} />
                  </span>
                  <span className={u.role === 'admin' ? 'acts' : 'acts wide-only'}>
                    {u.role === 'admin' ? (
                      <span className="admin-role">Admin</span>
                    ) : (
                      <>
                        {u.sharing && (
                          <button type="button" className="link tan" onClick={() => setOpen({ kind: 'disconnect', user: u })} aria-label={`Disconnect ${u.username}'s PC`}>
                            Disconnect PC
                          </button>
                        )}
                        <button type="button" className="link tan" onClick={() => setOpen({ kind: 'reset', user: u })} aria-label={`Reset password for ${u.username}`}>
                          Reset password
                        </button>
                        <button type="button" className="link danger" onClick={() => setOpen({ kind: 'remove', user: u })} aria-label={`Remove ${u.username}`}>
                          Remove
                        </button>
                      </>
                    )}
                  </span>
                  {u.role !== 'admin' && (
                    <button type="button" className="link tan phone-only" onClick={() => setOpen({ kind: 'manage', user: u })} aria-label={`Manage ${u.username}`}>
                      Manage
                    </button>
                  )}
                </li>
              ))}
            </ul>
          )}
        </section>
        <div>
          <section className="box" aria-labelledby="race-server-title">
            <h2 id="race-server-title">Race server program</h2>
            {!raceServer.data ? (
              raceServer.error ? <LoadError message={raceServer.error} retry={() => void raceServer.reload()} /> : <Loading what="status" />
            ) : (
              <>
                <p className="helper-state">
                  <Dot tone={raceServer.data.ready ? 'on' : 'off'} />
                  {raceServer.data.ready ? 'Ready' : 'Missing'}
                </p>
                {!raceServer.data.ready && (
                  <p className="dim">It arrives when a Vroom Helper on a PC with Assetto Corsa connects.</p>
                )}
              </>
            )}
          </section>
          <section className="box activity" aria-labelledby="activity-title">
            <h2 id="activity-title">Activity</h2>
            {!activity.data ? (
              activity.error ? <LoadError message={activity.error} retry={() => void activity.reload()} /> : <Loading what="activity" />
            ) : activity.data.length === 0 ? (
              <Empty>Nothing has happened yet.</Empty>
            ) : (
              <ul className="list">
                {activity.data.map((a, i) => (
                  <li className="need" key={`${a.at}-${i}`}>
                    <time className="tan" dateTime={a.at}>
                      {formatActivityTime(a.at)}
                    </time>
                    <div>{a.text}</div>
                  </li>
                ))}
              </ul>
            )}
          </section>
        </div>
      </div>
      )}

      {open?.kind === 'add' && (
        <AddAccount
          onClose={close}
          onAdded={(username, password) => {
            setOpen({ kind: 'password', username, password });
            refresh();
          }}
        />
      )}
      {open?.kind === 'password' && (
        <Dialog title="Temporary password" onClose={close} key="password">
          <p>
            Give this to {open.username}. It is shown only once, and must be changed at first sign-in.
          </p>
          <p className="code">{open.password}</p>
          <div className="row">
            <CopyButton text={open.password} label="Copy the temporary password" />
          </div>
          <div className="actions">
            <button type="button" className="btn go" onClick={close}>
              Done
            </button>
          </div>
        </Dialog>
      )}
      {open?.kind === 'manage' && (
        <Dialog title={open.user.username} onClose={close}>
          <p className="dim">{userNote(open.user)}</p>
          <div className="stack">
            {open.user.sharing && (
              <button type="button" className="btn wide" onClick={() => setOpen({ kind: 'disconnect', user: open.user })}>
                Disconnect PC
              </button>
            )}
            <button type="button" className="btn wide" onClick={() => setOpen({ kind: 'reset', user: open.user })}>
              Reset password
            </button>
            <button type="button" className="btn stop wide" onClick={() => setOpen({ kind: 'remove', user: open.user })}>
              Remove account
            </button>
            <button type="button" className="link" onClick={close}>
              Cancel
            </button>
          </div>
        </Dialog>
      )}
      {open?.kind === 'reset' && (
        <Confirm
          title="Reset password?"
          message={`${open.user.username} will be signed out everywhere and gets a new temporary password.`}
          action="Reset password"
          busy={busy}
          onConfirm={() => void reset(open.user)}
          onCancel={close}
        />
      )}
      {open?.kind === 'remove' && (
        <Confirm
          title="Remove account?"
          message={`${open.user.username} will not be able to sign in. Their events stay; their shared cars and tracks leave the list.`}
          action="Remove account"
          busy={busy}
          onConfirm={() => void remove(open.user)}
          onCancel={close}
        />
      )}
      {open?.kind === 'disconnect' && (
        <Confirm
          title="Disconnect PC?"
          message={`${open.user.username}'s cars and tracks leave the list. Events that are ready keep working.`}
          action="Disconnect"
          busy={busy}
          onConfirm={() => void disconnect(open.user)}
          onCancel={close}
        />
      )}
    </div>
  );
}
