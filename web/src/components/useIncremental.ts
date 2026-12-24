import { useCallback, useState } from 'react';

/** Shows a long list a page at a time, adding the next page as its end comes near. */
export function useIncremental<T>(items: T[], resetKey: string, size = 60) {
  const [state, setState] = useState({ key: resetKey, count: size });
  const count = state.key === resetKey ? state.count : size;

  const more = useCallback(
    () => setState((s) => ({ key: resetKey, count: (s.key === resetKey ? s.count : size) + size })),
    [resetKey, size],
  );

  const sentinel = useCallback(
    (node: HTMLElement | null) => {
      if (!node) return;
      const observer = new IntersectionObserver(
        (entries) => {
          if (entries.some((e) => e.isIntersecting)) more();
        },
        { rootMargin: '600px' },
      );
      observer.observe(node);
      return () => observer.disconnect();
    },
    // count: observe again after each page, so a sentinel that stays visible keeps loading.
    [more, count],
  );

  return { visible: items.slice(0, count), rest: Math.max(0, items.length - count), more, sentinel };
}
