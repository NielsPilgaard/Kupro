import type { PlanMilestone } from '../../api/gen/types.gen';
import { isClosed, states } from '../../lib/issues';

/** The search behind a milestone's "12 open": same issues, same projects as the plan counted (PlanService.OpenDue). */
export function openDueSearch(milestone: Pick<PlanMilestone, 'date' | 'projectKey'>, shownProjects?: string[]) {
  const projects = milestone.projectKey ? [milestone.projectKey] : (shownProjects ?? []);
  return [
    `due:<=${milestone.date}`,
    ...(projects.length ? [`project:${projects.join(',')}`] : []),
    `state:${states.filter((s) => !isClosed(s)).join(',')}`,
  ].join(' ');
}

/** Beside the card where there is room: after it, else before it, else over its end. */
export function flagPlace(start: number, end: number, width: number, text: string): { left: number } | { right: number } {
  // An estimate is enough to pick a side: about 7.5 px a letter, plus the badge.
  const room = text.length * 7.5 + 36;
  if (width - end >= room) return { left: Math.max(0, end) + 6 };
  if (start >= room) return { right: width - Math.min(start, width) + 6 };
  return { right: 6 };
}
