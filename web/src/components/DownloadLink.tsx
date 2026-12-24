import type { ReactNode } from 'react';
import { errorMessage } from '../api/client.ts';
import { startDownload } from '../lib/download.ts';
import { useApp } from '../state/app.tsx';

/** A plain link so the browser streams the file; Vroom Helper is checked first. */
export function DownloadLink(props: { href: string; label: string; className?: string; children: ReactNode }) {
  const { helper, notify } = useApp();

  if (!helper.data?.connected) {
    return (
      <span className={`${props.className ?? ''} disabled`} role="link" aria-disabled="true" aria-label={props.label} title="Vroom Helper is off">
        {props.children}
      </span>
    );
  }
  return (
    <a
      className={props.className}
      href={props.href}
      download
      aria-label={props.label}
      onClick={(e) => {
        if (e.ctrlKey || e.metaKey || e.shiftKey) return;
        e.preventDefault();
        startDownload(props.href, (message) => notify(message, true)).catch((error: unknown) =>
          notify(errorMessage(error), true),
        );
      }}
    >
      {props.children}
    </a>
  );
}
