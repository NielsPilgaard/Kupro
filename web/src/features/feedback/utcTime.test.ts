import { describe, expect, it } from 'vitest';
import { localToUtcTime, utcToLocalTime } from './utcTime';

describe('utcTime', () => {
  it.each(['2026-01-10T12:00:00Z', '2026-07-10T12:00:00Z'])("uses the browser's offset on the day (%s)", (iso) => {
    const day = new Date(iso);
    const minutes = (7 * 60 - day.getTimezoneOffset() + 1440) % 1440;
    const local = `${String(Math.floor(minutes / 60)).padStart(2, '0')}:${String(minutes % 60).padStart(2, '0')}`;
    expect(utcToLocalTime('07:00:00', day)).toBe(local);
    expect(localToUtcTime(local, day)).toBe('07:00:00');
  });
});
