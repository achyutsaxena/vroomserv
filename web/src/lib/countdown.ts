/** Seconds left now, counted down on this device from when the status arrived. */
export function remainingSeconds(secondsLeft: number, receivedAt: number, now: number): number {
  return Math.max(0, Math.round(secondsLeft) - Math.floor(Math.max(0, now - receivedAt) / 1000));
}

export function formatDuration(seconds: number): string {
  const total = Math.max(0, Math.floor(seconds));
  const hours = Math.floor(total / 3600);
  const minutes = Math.floor((total % 3600) / 60);
  const pad = (n: number) => String(n).padStart(2, '0');
  const tail = `${pad(minutes)}:${pad(total % 60)}`;
  return hours > 0 ? `${hours}:${tail}` : tail;
}
