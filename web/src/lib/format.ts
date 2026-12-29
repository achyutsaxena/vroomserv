export function formatBytes(bytes: number | null | undefined): string {
  if (bytes == null || bytes <= 0) return '';
  if (bytes >= 1024 ** 3) return `${(bytes / 1024 ** 3).toFixed(1)} GB`;
  if (bytes >= 1024 ** 2) return `${Math.round(bytes / 1024 ** 2)} MB`;
  return `${Math.max(1, Math.round(bytes / 1024))} KB`;
}

export function plural(count: number, word: string, many = `${word}s`): string {
  return `${count} ${count === 1 ? word : many}`;
}

/** "a", "a and b", "a, b and c". */
export function joinWords(words: string[]): string {
  if (words.length < 2) return words.join('');
  return `${words.slice(0, -1).join(', ')} and ${words[words.length - 1]}`;
}

function dayNumber(date: Date): number {
  return Math.round(new Date(date.getFullYear(), date.getMonth(), date.getDate()).getTime() / 86_400_000);
}

const shortDate = (date: Date) => date.toLocaleDateString('en-GB', { day: 'numeric', month: 'short' });
const shortTime = (date: Date) => date.toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' });

export function formatLastSeen(iso: string | null | undefined, now = new Date()): string {
  if (!iso) return 'Never signed in';
  const date = new Date(iso);
  const days = dayNumber(now) - dayNumber(date);
  if (days <= 0) return `Today at ${shortTime(date)}`;
  if (days === 1) return 'Yesterday';
  if (days < 7) return `${days} days ago`;
  return shortDate(date);
}

export function formatActivityTime(iso: string, now = new Date()): string {
  const date = new Date(iso);
  return dayNumber(now) === dayNumber(date) ? shortTime(date) : shortDate(date);
}

export const sessionNames = {
  booking: 'Booking',
  practice: 'Practice',
  qualify: 'Qualifying',
  race: 'Race',
} as const;

/**
 * A layout name without the track name in front of it, for showing next to the track name:
 * "Silverstone GP" at Silverstone is "GP". Empty when there is nothing more to say.
 */
export function layoutPart(track: string | null | undefined, layout: string | null | undefined): string {
  if (!layout) return '';
  if (!track || !layout.toLowerCase().startsWith(track.toLowerCase())) return layout;
  const rest = layout.slice(track.length);
  if (/^[\p{L}\p{N}]/u.test(rest)) return layout; // "Spa" is not the start of "Spanish"
  return rest.replace(/^[\s:\u2013\u2014-]+/, '');
}
