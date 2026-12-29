import { useCallback, useEffect, useState } from 'react';
import { useNavigate } from 'react-router';
import { errorMessage } from '../api/client.ts';
import { api } from '../api/index.ts';
import type { HelperStatus } from '../api/types.ts';
import { Confirm } from '../components/Dialog.tsx';
import { Dot, Empty, LoadError, Loading } from '../components/ui.tsx';
import { plural } from '../lib/format.ts';
import { useApp } from '../state/app.tsx';

const DOWNLOAD = 'https://github.com/achyutsaxena/vroomserv/releases/latest/download/vroomserv-windows-x64.zip';

// Each new code replaces the one before, so only one request runs at a time.
let pending: ReturnType<typeof api.pairingCode> | null = null;
const requestCode = () => (pending ??= api.pairingCode().finally(() => (pending = null)));

const TEN_MINUTES = 10 * 60_000;

/** A pairing code, made when the page asks for it and renewed when it expires. */
function usePairingCode() {
  const [code, setCode] = useState<{ code: string; renewAt: number }>();
  const [error, setError] = useState('');

  const make = useCallback(async () => {
    setError('');
    try {
      const made = await requestCode();
      const left = Date.parse(made.expiresAt) - Date.now();
      // A wrong clock on this device must not ask for a new code over and over.
      setCode({ code: made.code, renewAt: Date.now() + (left > 0 && left <= TEN_MINUTES ? left : TEN_MINUTES) });
    } catch (e) {
      setCode(undefined);
      setError(errorMessage(e));
    }
  }, []);

  useEffect(() => void make(), [make]);
  useEffect(() => {
    if (!code) return;
    // Checked by the clock, so it also works after the device has slept.
    const timer = window.setInterval(() => {
      if (Date.now() >= code.renewAt) void make();
    }, 1000);
    return () => window.clearInterval(timer);
  }, [code, make]);

  return { code: code?.code, error, retry: () => void make() };
}

function GetHelper() {
  return (
    <a className="btn sm" href={DOWNLOAD}>
      Get Vroom Helper
    </a>
  );
}

function UpdateNeeded() {
  return (
    <p className="callout update" role="alert">
      This Vroom Helper is too old. Download the new one.{' '}
      <a className="tan" href={DOWNLOAD}>
        Get Vroom Helper
      </a>
    </p>
  );
}

function WhatYouShare({ className = '' }: { className?: string }) {
  return (
    <section className={`box what ${className}`} aria-labelledby="share-title">
      <h2 id="share-title">What you share</h2>
      <ul>
        <li>Every car and track mod in your game folder. Others can use them in events and download them from your PC.</li>
        <li>Cars and tracks sold with the game or its DLC can be used in events, but never downloaded.</li>
        <li>Your game files are only read, never changed.</li>
      </ul>
    </section>
  );
}

function Connect({ status }: { status: HelperStatus }) {
  const { code, error, retry } = usePairingCode();
  return (
    <div className="pg helper-page">
      <h1>Share your cars and tracks</h1>
      <p className="dim lead">
        You only need this to share your own. You can already download mods, create events and join races without it.
      </p>
      <div className="cols">
        <section className="box big" aria-labelledby="connect-title">
          <h2 id="connect-title">Connect your PC</h2>
          {status.updateNeeded && <UpdateNeeded />}
          <ol className="steps">
            <li>
              <i aria-hidden="true">1</i>
              <span>Download Vroom Helper on the Windows PC that has Assetto Corsa, and unzip it.</span>
              <GetHelper />
            </li>
            <li>
              <i aria-hidden="true">2</i>
              <span>Open it and type this server address.</span>
              <b className="address-value">{window.location.host}</b>
            </li>
            <li>
              <i aria-hidden="true">3</i>
              <span>Type this code. It works once, for 10 minutes.</span>
              {code ? (
                // The gap is drawn, so copying gives the code alone.
                <b className="pair-code">
                  <span>{code.slice(0, 4)}</span>
                  <span>{code.slice(4)}</span>
                </b>
              ) : error ? (
                <LoadError message={error} retry={retry} />
              ) : (
                <Loading what="the code" />
              )}
            </li>
          </ol>
          <p className="dim waiting" role="status">
            <Dot tone="off" />
            Waiting for your PC
          </p>
        </section>
        <WhatYouShare />
      </div>
    </div>
  );
}

function Everyone() {
  const { people } = useApp();
  return (
    <section className="people" aria-labelledby="people-title">
      <h2 id="people-title">Everyone sharing</h2>
      {!people.data ? (
        people.error ? <LoadError message={people.error} retry={() => void people.reload()} /> : <Loading what="people" />
      ) : people.data.length === 0 ? (
        <Empty>Nobody is sharing yet.</Empty>
      ) : (
        <ul>
          {people.data.map((p) => (
            <li className="need" key={p.userId}>
              <div>
                <h3>{p.username}</h3>
                <span className="dim">
                  {plural(p.carCount, 'car')}, {plural(p.trackCount, 'track')}
                </span>
              </div>
              <span className={p.connected ? undefined : 'dim'}>
                <Dot tone={p.connected ? 'on' : 'off'} />
                {p.connected ? 'Online' : 'Offline'}
              </span>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

function Connected({ status }: { status: HelperStatus }) {
  const { helper, people, catalogue, notify } = useApp();
  const navigate = useNavigate();
  const [asking, setAsking] = useState(false);
  const [busy, setBusy] = useState(false);

  async function disconnect() {
    setBusy(true);
    try {
      await api.disconnectHelper();
      void helper.reload();
      void people.reload();
      void catalogue.reload();
    } catch (error) {
      notify(errorMessage(error), true);
    }
    setBusy(false);
    setAsking(false);
  }

  return (
    <div className="pg helper-page">
      <h1>My Vroom Helper</h1>
      <div className="cols">
        <div>
          <section className="box big" aria-label="Your PC">
            {status.updateNeeded && <UpdateNeeded />}
            <p role="status">
              <Dot tone={status.connected ? 'on' : 'off'} />
              {status.connected ? 'Connected' : 'Not connected'}
            </p>
            <dl className="stats">
              <div>
                <dt>{status.carCount === 1 ? 'car shared' : 'cars shared'}</dt>
                <dd>
                  <b>{status.carCount}</b>
                </dd>
              </div>
              <div>
                <dt>{status.trackCount === 1 ? 'track shared' : 'tracks shared'}</dt>
                <dd>
                  <b>{status.trackCount}</b>
                </dd>
              </div>
            </dl>
            {status.filesLeft > 0 && (
              <p className="tan left">
                Race files of {plural(status.filesLeft, 'car or track', 'cars and tracks')} still to arrive.
              </p>
            )}
            <p className="dim wide-only">
              Close Vroom Helper at any time. Your cars and tracks stay in the list and can still be used in events, but
              nobody can download them until you open it again.
            </p>
            <div className="row helper-actions">
              <button type="button" className="btn sm" onClick={() => navigate('/helper/connect')}>
                Connect another PC
              </button>
              <button type="button" className="link danger" onClick={() => setAsking(true)}>
                Disconnect
              </button>
            </div>
          </section>
          <Everyone />
        </div>
        <WhatYouShare className="wide-only" />
      </div>
      {asking && (
        <Confirm
          title="Disconnect Vroom Helper?"
          message="Your cars and tracks leave the list. Events that are ready keep working."
          action="Disconnect"
          busy={busy}
          onConfirm={() => void disconnect()}
          onCancel={() => setAsking(false)}
        />
      )}
    </div>
  );
}

/** Connecting a second PC leaves the status paired, so a newly sent library tells that it arrived. */
function ConnectAnother({ status }: { status: HelperStatus }) {
  const navigate = useNavigate();
  const [before] = useState(status.catalogueUpdatedAt);
  const arrived = status.catalogueUpdatedAt !== before;
  useEffect(() => {
    if (arrived) navigate('/helper', { replace: true });
  }, [arrived, navigate]);
  return <Connect status={status} />;
}

export function Helper({ another = false }: { another?: boolean }) {
  const { helper } = useApp();
  const status = helper.data;
  if (!status) {
    return helper.error ? <LoadError message={helper.error} retry={() => void helper.reload()} /> : <Loading what="status" />;
  }
  if (!status.paired) return <Connect status={status} />;
  return another ? <ConnectAnother status={status} /> : <Connected status={status} />;
}
