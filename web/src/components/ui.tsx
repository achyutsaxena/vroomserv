import { useEffect, type ReactNode } from 'react';
import { useLook } from '../look.ts';
import { useRetryingPicture } from './useRetryingPicture.ts';

export function Dot({ tone = 'on' }: { tone?: 'on' | 'off' | 'bad' | 'wait' }) {
  return <i className={`dot dot-${tone}`} aria-hidden="true" />;
}

export function Loading({ what }: { what: string }) {
  return (
    <p className="state dim" role="status">
      Loading {what}…
    </p>
  );
}

export function LoadError({ message, retry }: { message: string; retry: () => void }) {
  return (
    <div className="state" role="alert">
      <p className="problem">{message}</p>
      <button type="button" className="btn sm" onClick={retry}>
        Try again
      </button>
    </div>
  );
}

export function Empty({ children }: { children: ReactNode }) {
  return <p className="state dim">{children}</p>;
}

/** The logo, or the name in its place. */
export function Logo({ className }: { className?: string }) {
  const { logo, name } = useLook();
  return logo ? (
    <img className={className} src={logo} alt={name} />
  ) : (
    <span className={`wordmark ${className ?? ''}`}>{name}</span>
  );
}

/** A lazily loaded picture, with the wallpaper standing in when there is none or it has not loaded. */
export function Thumb({ src: url, className }: { src?: string | null; className?: string }) {
  const { src, fail } = useRetryingPicture(url);
  const { background } = useLook();
  return (
    <img
      className={src ? className : `${className ?? ''} nopic`}
      src={src ?? background ?? BLANK}
      onError={src ? fail : undefined}
      alt=""
      loading="lazy"
      decoding="async"
      draggable={false}
    />
  );
}

/** A box with a catalogue picture behind it, with the wallpaper in the same way. */
export function Picture({ url, className, children }: { url?: string | null; className: string; children?: ReactNode }) {
  const { src, fail } = useRetryingPicture(url);
  const { background } = useLook();

  // A background gives no error event, so load the same address once to find out.
  useEffect(() => {
    if (!src) return;
    const image = new Image();
    image.onerror = fail;
    image.src = src;
    return () => {
      image.onerror = null;
    };
  }, [src, fail]);

  return (
    <div
      className={src ? className : `${className} nopic`}
      style={
        src
          ? { backgroundImage: `url("${src}")` }
          : background
            ? { backgroundImage: `url("${background}")`, backgroundPosition: 'left center' }
            : undefined
      }
    >
      {children}
    </div>
  );
}

const BLANK = 'data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7';

/** A track outline: it has no stand-in, so its space stays empty until it loads. */
export function Outline({ url }: { url: string }) {
  const { src, fail } = useRetryingPicture(url);
  return <img src={src ?? BLANK} onError={src ? fail : undefined} alt="" />;
}

export function Field(props: { label: string; error?: string; help?: string | null; children: ReactNode; className?: string }) {
  return (
    <label className={`field ${props.className ?? ''} ${props.error ? 'invalid' : ''}`}>
      <span>{props.label}</span>
      {props.children}
      {props.help && <small>{props.help}</small>}
      {props.error && (
        <small className="problem" role="alert">
          {props.error}
        </small>
      )}
    </label>
  );
}
