import type { ReactNode } from 'react';
import { startDownload } from '../lib/download.ts';
import { useApp } from '../state/app.tsx';

/** A plain link so the browser streams the file. Nobody needs a Vroom Helper to download. */
export function DownloadLink(props: {
  href: string;
  label: string;
  className?: string;
  onError?: () => void;
  children: ReactNode;
}) {
  const { notify } = useApp();
  return (
    <a
      className={props.className}
      href={props.href}
      download
      aria-label={props.label}
      onClick={(e) => {
        if (e.ctrlKey || e.metaKey || e.shiftKey) return;
        e.preventDefault();
        startDownload(props.href, (message) => {
          notify(message, true);
          props.onError?.();
        });
      }}
    >
      {props.children}
    </a>
  );
}
