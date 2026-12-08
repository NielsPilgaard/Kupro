import { describe, expect, it } from 'vitest';
import { sprintNotice } from './sprintNotice';

const sprint = (name: string, state: 'planned' | 'active' | 'closed', startDate: string, endDate: string) => ({ name, state, startDate, endDate });

describe('sprintNotice', () => {
  const today = '2026-12-08';

  it('says when the active sprint ended before today', () => {
    const active = sprint('Sprint 4', 'active', '2026-11-24', '2026-12-05');
    expect(sprintNotice([active], today)).toEqual({ kind: 'ended', sprint: active });
  });

  it('says nothing on the active sprint last day', () => {
    expect(sprintNotice([sprint('Sprint 4', 'active', '2026-11-24', today)], today)).toBeNull();
  });

  it('ignores planned sprints while one is active', () => {
    const sprints = [sprint('Sprint 4', 'active', '2026-12-01', '2026-12-14'), sprint('Sprint 5', 'planned', '2026-12-01', '2026-12-14')];
    expect(sprintNotice(sprints, today)).toBeNull();
  });

  it('names the earliest planned sprint whose start date has come', () => {
    const late = sprint('Sprint 6', 'planned', '2026-12-08', '2026-12-21');
    const early = sprint('Sprint 5', 'planned', '2026-12-01', '2026-12-07');
    expect(sprintNotice([late, early, sprint('Sprint 7', 'planned', '2026-12-22', '2027-01-04')], today)).toEqual({ kind: 'due', sprint: early });
  });

  it('says nothing when planned sprints start later', () => {
    expect(sprintNotice([sprint('Sprint 5', 'planned', '2026-12-09', '2026-12-22'), sprint('Sprint 3', 'closed', '2026-11-01', '2026-11-14')], today)).toBeNull();
  });
});
