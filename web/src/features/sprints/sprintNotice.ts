import type { SprintResponse } from '../../api/gen/types.gen';

type Dated = Pick<SprintResponse, 'state' | 'startDate' | 'endDate'>;

/**
 * When the calendar and the sprints disagree (task 045): the active sprint's end date has passed, or, with no active
 * sprint, the earliest planned one's start date has come. Sprints start and close by hand (task 010), so this is
 * information only. `today` is an ISO date.
 */
export function sprintNotice<S extends Dated>(sprints: S[], today: string): { kind: 'ended' | 'due'; sprint: S } | null {
  const active = sprints.find((s) => s.state === 'active');
  if (active) return active.endDate < today ? { kind: 'ended', sprint: active } : null;
  const due = sprints.filter((s) => s.state === 'planned' && s.startDate <= today).sort((a, b) => a.startDate.localeCompare(b.startDate))[0];
  return due ? { kind: 'due', sprint: due } : null;
}
