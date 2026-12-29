import { HubConnectionBuilder, HubConnectionState, LogLevel } from '@microsoft/signalr';
import { createContext, useCallback, useContext, useEffect, useRef, useState, type ReactNode } from 'react';
import { api } from '../api/index.ts';
import type { Catalogue, EventSummary, HelperStatus, Me, Person, RaceStatus } from '../api/types.ts';
import { useResource, type Resource } from './useResource.ts';

export interface Notice {
  id: number;
  text: string;
  error: boolean;
}

interface AppState {
  me: Me;
  /** The signed-in user's own Vroom Helper. */
  helper: Resource<HelperStatus>;
  /** Everyone with a library. */
  people: Resource<Person[]>;
  race: Resource<RaceStatus>;
  events: Resource<EventSummary[]>;
  catalogue: Resource<Catalogue>;
  /** True while live updates are down. */
  reconnecting: boolean;
  /** Goes up whenever something happened that the activity list may show. */
  changes: number;
  notices: Notice[];
  notify: (text: string, error?: boolean) => void;
  dismiss: (id: number) => void;
  signOut: () => Promise<void>;
  setMe: (me: Me) => void;
}

const AppContext = createContext<AppState | null>(null);

export function useApp(): AppState {
  const value = useContext(AppContext);
  if (!value) throw new Error('useApp needs AppProvider');
  return value;
}

export function AppProvider(props: {
  me: Me;
  setMe: (me: Me) => void;
  signOut: () => Promise<void>;
  children: ReactNode;
}) {
  const helper = useResource(api.helperStatus);
  const people = useResource(api.people);
  const race = useResource(api.race);
  const events = useResource(api.events);
  const catalogue = useResource(api.catalogue);
  const [reconnecting, setReconnecting] = useState(false);
  const [changes, setChanges] = useState(0);
  const [notices, setNotices] = useState<Notice[]>([]);
  const nextNotice = useRef(1);

  const dismiss = useCallback((id: number) => setNotices((list) => list.filter((n) => n.id !== id)), []);
  const notify = useCallback(
    (text: string, error = false) => {
      const id = nextNotice.current++;
      setNotices((list) => [...list.slice(-2), { id, text, error }]);
      window.setTimeout(() => dismiss(id), error ? 9000 : 4000);
    },
    [dismiss],
  );

  const { reload: reloadHelper } = helper;
  const { reload: reloadPeople } = people;
  const { reload: reloadRace, set: setRace } = race;
  const { reload: reloadEvents } = events;
  const { reload: reloadCatalogue } = catalogue;

  useEffect(() => {
    const reloadAll = () => {
      void reloadHelper();
      void reloadPeople();
      void reloadRace();
      void reloadEvents();
      void reloadCatalogue();
      setChanges((n) => n + 1);
    };
    reloadAll();

    let stopped = false;
    let retry: number | undefined;
    const connection = new HubConnectionBuilder()
      .withUrl('/hubs/app')
      .withAutomaticReconnect({ nextRetryDelayInMilliseconds: (c) => Math.min(1000 * 2 ** c.previousRetryCount, 10_000) })
      .configureLogging(LogLevel.None)
      .build();
    const changed = () => setChanges((n) => n + 1);
    connection.on('raceChanged', (status: RaceStatus) => {
      setRace(status);
      changed();
    });
    connection.on('eventsChanged', () => {
      void reloadEvents();
      changed();
    });
    connection.on('helperChanged', () => {
      void reloadHelper();
      void reloadPeople();
      changed();
    });
    connection.on('catalogueChanged', () => {
      void reloadCatalogue();
      void reloadHelper();
      void reloadPeople();
    });
    connection.onreconnecting(() => setReconnecting(true));
    connection.onreconnected(() => {
      setReconnecting(false);
      reloadAll();
    });

    const connect = async (again: boolean) => {
      if (stopped || connection.state !== HubConnectionState.Disconnected) return;
      try {
        await connection.start();
        setReconnecting(false);
        if (again) reloadAll();
      } catch {
        if (stopped) return;
        setReconnecting(true);
        retry = window.setTimeout(() => void connect(true), 5000);
      }
    };
    connection.onclose(() => {
      if (stopped) return;
      setReconnecting(true);
      retry = window.setTimeout(() => void connect(true), 5000);
    });
    void connect(false);

    return () => {
      stopped = true;
      window.clearTimeout(retry);
      void connection.stop();
    };
  }, [reloadHelper, reloadPeople, reloadRace, reloadEvents, reloadCatalogue, setRace]);

  const value: AppState = {
    me: props.me,
    setMe: props.setMe,
    signOut: props.signOut,
    helper,
    people,
    race,
    events,
    catalogue,
    reconnecting,
    changes,
    notices,
    notify,
    dismiss,
  };
  return <AppContext.Provider value={value}>{props.children}</AppContext.Provider>;
}
