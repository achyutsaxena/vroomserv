import { useCallback, useEffect, useState } from 'react';
import { retryUrl, startRetry } from '../lib/retry.ts';

/**
 * The address to show for a catalogue picture, or undefined while it has failed to load (show the
 * placeholder then). Call `fail` when it does not load; it is tried again in the background.
 */
export function useRetryingPicture(url: string | null | undefined) {
  const [state, setState] = useState({ url, attempt: 0, failed: false });
  // State left over from another picture does not count.
  const { attempt, failed } = state.url === url ? state : { attempt: 0, failed: false };
  const fail = useCallback(() => setState({ url, attempt, failed: true }), [url, attempt]);

  useEffect(() => {
    if (!url || !failed) return;
    return startRetry(
      (n, done) => {
        const image = new Image();
        image.onload = () => done(true);
        image.onerror = () => done(false);
        image.src = retryUrl(url, attempt + n);
      },
      (n) => setState({ url, attempt: attempt + n, failed: false }),
    );
  }, [url, failed, attempt]);

  return { src: url && !failed ? retryUrl(url, attempt) : undefined, fail };
}
