import { api } from '../api/index.ts';

export const downloadUrl = (kind: 'cars' | 'tracks' | 'events', id: string | number) =>
  `/api/downloads/${kind}/${encodeURIComponent(id)}`;

const FRAME = 'download-frame';

/**
 * A hidden frame takes the download so the app never navigates away. A file (an attachment) is streamed
 * to disk by the browser and never loads in the frame; only an error reply does, and its message is shown.
 */
function openInFrame(url: string, onError: (message: string) => void) {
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

/** Checks Vroom Helper first, then lets the browser stream the file. */
export async function startDownload(url: string, onError: (message: string) => void): Promise<void> {
  const status = await api.helperStatus();
  if (!status.connected) throw new Error('Vroom Helper is off, so this cannot be downloaded now.');
  openInFrame(url, onError);
}
