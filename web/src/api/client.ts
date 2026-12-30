export class ApiError extends Error {
  readonly status: number;
  readonly code?: string;
  readonly body: Record<string, unknown>;

  constructor(status: number, message: string, code?: string, body: Record<string, unknown> = {}) {
    super(message);
    this.status = status;
    this.code = code;
    this.body = body;
  }
}

type Listener = (error: ApiError) => void;
const listeners = new Set<Listener>();

/** Hears every failed call, so a lost session can be handled in one place. */
export function onApiError(listener: Listener): () => void {
  listeners.add(listener);
  return () => void listeners.delete(listener);
}

export async function toApiError(response: Response): Promise<ApiError> {
  let body: Record<string, unknown> = {};
  try {
    const parsed: unknown = await response.json();
    if (parsed && typeof parsed === 'object') body = parsed as Record<string, unknown>;
  } catch {
    // Not JSON, for example a proxy error page.
  }
  const fallback =
    response.status >= 500
      ? 'The server has a problem. Try again in a moment.'
      : `The request failed (${response.status}).`;
  const message = typeof body.message === 'string' && body.message ? body.message : fallback;
  const code = typeof body.code === 'string' ? body.code : undefined;
  return new ApiError(response.status, message, code, body);
}

export async function request<T>(method: string, path: string, body?: unknown): Promise<T> {
  let response: Response;
  // Forms and files go as they are; everything else as JSON.
  const asIs = body instanceof FormData || body instanceof Blob;
  try {
    response = await fetch(path, {
      method,
      credentials: 'same-origin',
      // The browser names a form's type itself, with the boundary.
      headers:
        body === undefined || body instanceof FormData
          ? undefined
          : { 'Content-Type': body instanceof Blob ? 'application/zip' : 'application/json' },
      body: body === undefined ? undefined : asIs ? body : JSON.stringify(body),
    });
  } catch {
    throw new ApiError(0, 'Cannot reach the server. Check that Tailscale is on.');
  }
  if (!response.ok) {
    const error = await toApiError(response);
    listeners.forEach((listener) => listener(error));
    throw error;
  }
  if (response.status === 204) return undefined as T;
  const text = await response.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

export function errorMessage(error: unknown): string {
  return error instanceof Error ? error.message : 'Something went wrong.';
}
