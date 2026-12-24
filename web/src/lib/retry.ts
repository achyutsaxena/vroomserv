/** A picture can be missing for a minute or so after the first pairing, while Vroom Helper uploads it. */
export const RETRY_EVERY_MS = 5000;
export const RETRY_TIMES = 36; // about three minutes

/**
 * Tries again every few seconds until one attempt works or the tries run out.
 * Returns a stop function, after which nothing more is tried or reported.
 */
export function startRetry(
  probe: (attempt: number, done: (loaded: boolean) => void) => void,
  onLoaded: (attempt: number) => void,
  every = RETRY_EVERY_MS,
  times = RETRY_TIMES,
): () => void {
  let stopped = false;
  let timer: ReturnType<typeof setTimeout> | undefined;
  const next = (attempt: number) => {
    if (attempt > times) return;
    timer = setTimeout(() => {
      probe(attempt, (loaded) => {
        if (stopped) return;
        if (loaded) onLoaded(attempt);
        else next(attempt + 1);
      });
    }, every);
  };
  next(1);
  return () => {
    stopped = true;
    clearTimeout(timer);
  };
}

/** A new address for each attempt, so the browser asks the server again. */
export function retryUrl(url: string, attempt: number): string {
  return attempt ? `${url}${url.includes('?') ? '&' : '?'}retry=${attempt}` : url;
}
