/** One mod. Without a version the server picks the default entry. */
export const modUrl = (kind: 'car' | 'track', id: string, version?: string | null) =>
  `/api/downloads/${kind}s/${encodeURIComponent(id)}${version ? `?version=${encodeURIComponent(version)}` : ''}`;

/** One person's part of an event's download plan. */
export const partUrl = (eventId: number, userId: number) => `/api/downloads/events/${eventId}?from=${userId}`;

const FRAME = 'download-frame';

/**
 * A hidden frame takes the download so the app never navigates away. A file (an attachment) is streamed
 * to disk by the browser and never loads in the frame; only an error reply does, and its message is shown.
 */
export function startDownload(url: string, onError: (message: string) => void) {
  document.getElementById(`${FRAME}:${url}`)?.remove();
  const frame = document.createElement('iframe');
  frame.id = `${FRAME}:${url}`;
  frame.hidden = true;
  frame.title = 'Download';
  frame.addEventListener('load', () => {
    const text = frame.contentDocument?.body?.textContent ?? '';
    if (text) onError(errorFromBody(text));
  });
  frame.src = url;
  document.body.appendChild(frame);
}

export function errorFromBody(text: string): string {
  try {
    const body = JSON.parse(text) as { message?: unknown };
    if (typeof body.message === 'string' && body.message) return body.message;
  } catch {
    // Not JSON, for example a proxy error page.
  }
  return 'The download failed. Try again in a moment.';
}

