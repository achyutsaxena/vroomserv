import { useCallback, useMemo, useRef, useState } from 'react';
import { errorMessage } from '../api/client.ts';
import { coalesce } from '../lib/coalesce.ts';

export interface Resource<T> {
  data?: T;
  error?: string;
  loading: boolean;
  /** When the current data arrived on this device. */
  receivedAt: number;
  reload: () => Promise<void>;
  set: (data: T) => void;
}

/**
 * One server value. Reloading keeps the old data on screen, reloads asked for in quick succession do
 * not pile up, and late replies never overwrite newer ones.
 */
export function useResource<T>(fetcher: () => Promise<T>): Resource<T> {
  const [state, setState] = useState<{ data?: T; error?: string; loading: boolean; receivedAt: number }>({
    loading: true,
    receivedAt: 0,
  });
  const latest = useRef(0);

  const set = useCallback((data: T) => {
    latest.current += 1;
    setState({ data, loading: false, receivedAt: Date.now() });
  }, []);

  const reload = useMemo(
    () =>
      coalesce(async () => {
        const mine = ++latest.current;
        try {
          const data = await fetcher();
          if (mine === latest.current) setState({ data, loading: false, receivedAt: Date.now() });
        } catch (error) {
          if (mine === latest.current) setState((s) => ({ ...s, error: errorMessage(error), loading: false }));
        }
      }),
    [fetcher],
  );

  return { ...state, reload, set };
}
