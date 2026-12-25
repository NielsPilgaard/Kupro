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

/** Beside the card, after it or else before it; null when neither side has room, as a flag never covers a card. */
export function flagPlace(start: number, end: number, width: number, text: string): { left: number } | { right: number } | null {
  // An estimate is enough to pick a side: about 7.5 px a letter, plus the badge.
  const room = text.length * 7.5 + 36;
  if (width - end >= room) return { left: Math.max(0, end) + 6 };
  if (start >= room) return { right: width - Math.min(start, width) + 6 };
  return null;
}

/** Lines the milestone labels take before a name is shortened instead. */
const LANES = 3;

/**
 * Puts each milestone's label (in date order) on the first line where it fits. With three lines full, the label before it
 * gives way: its name is cut, never its count. Labels never overlap; where even that doesn't fit, there is a fourth line.
 */
export function milestoneLabels(labels: { x: number; name: string; count: string }[]) {
  // Estimates, in bold 11 px: about 7.2 px a letter. A label too wide for its estimate is cut at the next one.
  const px = (text: string) => text.length * 7.2;
  const needs = labels.map((l) => px(l.name) + (l.count ? px(` · ${l.count}`) : 0) + 10);
  const least = labels.map((l) => px(l.name.slice(0, 4)) + (l.count ? px(` · ${l.count}`) : 0) + 10);
  const last: number[] = [];
  const at = labels.map((): { lane: number; maxWidth?: number } => ({ lane: 0 }));
  labels.forEach(({ x }, i) => {
    const gap = (lane: number) => x - labels[last[lane]!]!.x;
    let lane = last.findIndex((prev, l) => gap(l) >= needs[prev]!);
    if (lane === -1 && last.length >= LANES) {
      const spare = last.map((prev, l) => gap(l) - least[prev]!);
      const best = spare.indexOf(Math.max(...spare));
      if (spare[best]! >= 0) lane = best;
    }
    if (lane === -1) lane = last.length;
    else at[last[lane]!]!.maxWidth = gap(lane) - 8;
    at[i]!.lane = lane;
    last[lane] = i;
  });
  return { at, lanes: last.length };
}
