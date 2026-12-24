const two = (n: number) => String(n).padStart(2, '0');

/** "07:00:00" in UTC as "08:00" on this browser's clock, with today's offset. */
export function utcToLocalTime(utc: string, today = new Date()) {
  const [h = 0, m = 0] = utc.split(':').map(Number);
  const at = new Date(today);
  at.setUTCHours(h, m, 0, 0);
  return `${two(at.getHours())}:${two(at.getMinutes())}`;
}

/** "08:00" on this browser's clock as "07:00:00" in UTC, with today's offset. */
export function localToUtcTime(local: string, today = new Date()) {
  const [h = 0, m = 0] = local.split(':').map(Number);
  const at = new Date(today);
  at.setHours(h, m, 0, 0);
  return `${two(at.getUTCHours())}:${two(at.getUTCMinutes())}:00`;
}
