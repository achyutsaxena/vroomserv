import { useState } from 'react';
import { ApiError, errorMessage } from '../api/client.ts';
import { api } from '../api/index.ts';
import { plural } from '../lib/format.ts';
import { useApp } from '../state/app.tsx';
import { Confirm } from './Dialog.tsx';

type Pending = { kind: 'stop' } | { kind: 'start'; eventId: number };

/** Start and stop, asking first when drivers are connected. Render `dialog` once. */
export function useRaceActions(onStarted?: () => void) {
  const { race, events, notify } = useApp();
  const [busy, setBusy] = useState(false);
  const [asking, setAsking] = useState<{ action: Pending; drivers: number } | null>(null);

  async function run(action: Pending, confirm: boolean) {
    setBusy(true);
    try {
      const status =
        action.kind === 'stop' ? await api.stopRace(confirm) : await api.startEvent(action.eventId, confirm);
      race.set(status);
      void events.reload();
      setAsking(null);
      if (action.kind === 'start') onStarted?.();
    } catch (error) {
      if (error instanceof ApiError && error.code === 'driversConnected') {
        const drivers = error.body.drivers;
        setAsking({ action, drivers: Array.isArray(drivers) ? drivers.length : Number(drivers) || 0 });
      } else {
        setAsking(null);
        notify(errorMessage(error), true);
      }
    } finally {
      setBusy(false);
    }
  }

  const connected = asking
    ? asking.drivers > 1
      ? `${asking.drivers} drivers are connected.`
      : asking.drivers === 1
        ? `${plural(1, 'driver')} is connected.`
        : 'Drivers are connected.'
    : '';

  const dialog = asking && (
    <Confirm
      title={asking.action.kind === 'stop' ? 'Stop the race?' : 'Replace the race?'}
      message={
        asking.action.kind === 'stop'
          ? `${connected} Stop the race anyway?`
          : `${connected} Stop the race and start this one anyway?`
      }
      action={asking.action.kind === 'stop' ? 'Stop race' : 'Stop and start'}
      busy={busy}
      onConfirm={() => void run(asking.action, true)}
      onCancel={() => setAsking(null)}
    />
  );

  return {
    busy,
    dialog,
    stop: () => void run({ kind: 'stop' }, false),
    start: (eventId: number) => void run({ kind: 'start', eventId }, false),
  };
}
