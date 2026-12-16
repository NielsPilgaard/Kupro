import type { ImportMapping, ImportPlan, ImportRunResponse, MemberResponse, PersonTarget, PlanEpic, ProjectTarget, SourceColumn, SourceDescription, SourcePerson } from '../../api/gen/types.gen';
import { keyOf } from '../../lib/format';

/** The guided steps of a new import (task 023, prototype 11). Hierarchy shows only for four-level sources. */
export type StepId = 'source' | 'projects' | 'columns' | 'hierarchy' | 'types' | 'states' | 'people' | 'fields' | 'effort' | 'review';

const allSteps: StepId[] = ['source', 'projects', 'columns', 'hierarchy', 'types', 'states', 'people', 'fields', 'effort', 'review'];

export function stepsFor(plan: ImportPlan | undefined, description?: SourceDescription): StepId[] {
  const columns = description?.columns?.some((c) => c.roles?.length);
  return allSteps.filter((s) => (s !== 'hierarchy' || plan?.fourLevels) && (s !== 'columns' || columns));
}

/** The roles a board column can fill, in the order the Columns step lists them. */
export const columnRoles = ['status', 'people', 'timeline', 'date', 'estimate', 'points'] as const;
export type ColumnRole = (typeof columnRoles)[number];

/** The column filling each role on a board: the owner's pick ("" for none), else the connector's. */
export function pickedColumns(description: SourceDescription | undefined, mapping: ImportMapping | undefined, project: string) {
  const roles: Partial<Record<ColumnRole, string>> = {};
  for (const c of description?.columns ?? []) if (c.project === project && c.role) roles[c.role as ColumnRole] = c.id;
  for (const [role, column] of Object.entries(mapping?.scope?.columns?.[project] ?? {})) {
    if (column) roles[role as ColumnRole] = column;
    else delete roles[role as ColumnRole];
  }
  return roles;
}

/** The boards the read covers: the picked ones, or all but archived ones. */
function boardsInScope(description: SourceDescription | undefined, mapping: ImportMapping | undefined) {
  const scope = mapping?.scope?.projects ?? [];
  return (description?.projects ?? []).filter((p) => (scope.length === 0 ? !p.archived : scope.includes(p.id)));
}

/** Columns Kupro wasn't sure of, on boards in scope, that the owner hasn't answered for yet. */
export function openQuestions(description: SourceDescription | undefined, mapping: ImportMapping | undefined): SourceColumn[] {
  const boards = new Set(boardsInScope(description, mapping).map((p) => p.id));
  return (description?.columns ?? []).filter((c) => c.ask && c.role && boards.has(c.project) && mapping?.scope?.columns?.[c.project]?.[c.role] === undefined);
}

/**
 * Which statuses and fields the picked columns give, as the snapshot keeps them: a status column not picked gives no
 * statuses, and a column filling a role is no field. Sources without columns keep everything.
 */
export function columnFilter(description: SourceDescription | undefined, mapping: ImportMapping | undefined) {
  const columns = description?.columns ?? [];
  const picked = new Map<string, Partial<Record<ColumnRole, string>>>();
  for (const c of columns) if (!picked.has(c.project)) picked.set(c.project, pickedColumns(description, mapping, c.project));
  const isPicked = (c: SourceColumn) => Object.values(picked.get(c.project) ?? {}).includes(c.id);
  const listed = new Set(columns.flatMap((c) => c.labels ?? []));
  const labels = new Set(columns.filter((c) => picked.get(c.project)?.status === c.id).flatMap((c) => c.labels ?? []));
  const columnFields = new Set(columns.flatMap((c) => (c.field ? [c.field] : [])));
  const fields = new Set(columns.flatMap((c) => (c.field && !isPicked(c) ? [c.field] : [])));
  return {
    status: (id: string) => !listed.has(id) || labels.has(id),
    field: (id: string) => !columnFields.has(id) || fields.has(id),
  };
}

/** What the owner decided for an Epic: `epic` leaves it one, `out` leaves it and everything under it behind. */
export type EpicChoice = 'epic' | 'project' | 'out';

export function epicChoice(mapping: ImportMapping, id: string): EpicChoice {
  return mapping.epicProjects?.[id] ? 'project' : mapping.scope?.skipEpics?.includes(id) ? 'out' : 'epic';
}

/** The mapping with one Epic decided. `target` is its project; only the `project` choice has one. */
export function decideEpic(mapping: ImportMapping, id: string, choice: EpicChoice, target?: ProjectTarget): ImportMapping {
  const projects = { ...mapping.epicProjects };
  delete projects[id];
  const skipped = (mapping.scope?.skipEpics ?? []).filter((x) => x !== id);
  return {
    ...mapping,
    epicProjects: choice === 'project' && target ? { ...projects, [id]: target } : projects,
    scope: { ...mapping.scope, skipEpics: choice === 'out' ? [...skipped, id] : skipped },
  };
}

/** A new project for an Epic: its title, and a key from it that neither the workspace nor the import uses yet. */
export function proposeEpicProject(mapping: ImportMapping, epic: Pick<PlanEpic, 'title'>, taken: string[]): ProjectTarget {
  const used = new Set([...taken, ...Object.values(mapping.projects ?? {}).map((p) => p.key), ...Object.values(mapping.epicProjects ?? {}).map((p) => p.key)]);
  const letters = keyOf(epic.title);
  const base = letters.length > 1 ? letters : 'EPIC';
  let key = base;
  for (let n = 2; used.has(key); n++) key = `${base}${n}`;
  return { key, name: epic.title };
}

/** Every open Epic nobody decided on yet becomes a project. Imported ones wait for the owner: their items stay where they are. */
export function openEpicsToProjects(mapping: ImportMapping, epics: PlanEpic[], taken: string[]): ImportMapping {
  return epics
    .filter((e) => e.open && !e.imported && epicChoice(mapping, e.sourceId) === 'epic')
    .reduce((m, e) => decideEpic(m, e.sourceId, 'project', proposeEpicProject(m, e, taken)), mapping);
}

/** The plan's Epics by source project. One whose project the source no longer says goes with the first. */
export function epicsByProject(plan: ImportPlan | undefined, projects: string[]): Map<string, PlanEpic[]> {
  const rows = new Map<string, PlanEpic[]>();
  for (const epic of plan?.epics ?? []) {
    const project = epic.project && projects.includes(epic.project) ? epic.project : projects[0];
    if (project) rows.set(project, [...(rows.get(project) ?? []), epic]);
  }
  return rows;
}

/** Choices with no default: the owner made them in the wizard (saved in the mapping's `setup`), or before the first run. */
export interface Decisions {
  fold: boolean;
  effort: boolean;
}

/** What the owner has answered. After a first commit every question counts as answered. */
export function decisionsOf(mapping: ImportMapping | undefined, hadCommit: boolean): Decisions {
  return {
    fold: mapping?.setup?.fold ?? hadCommit,
    effort: mapping?.setup?.effort ?? (hadCommit || mapping?.hoursPerPoint != null),
  };
}

/** The step to open: the one in the URL, else where setup was left on any machine. A source that can't be read has only its own. */
export function stepToOpen(steps: StepId[], ctx: { wanted?: StepId; saved?: string | null; connected: boolean; failed: boolean }): StepId {
  if (ctx.failed) return 'source';
  if (ctx.wanted && steps.includes(ctx.wanted)) return ctx.wanted;
  if (!ctx.connected) return 'source';
  return steps.find((s) => s === ctx.saved) ?? 'projects';
}

export type StepStatus = 'done' | 'attn' | 'todo' | 'locked';

/** The later of two steps: the furthest one reached so far. */
export const furthest = (a: StepId, b: StepId): StepId => (allSteps.indexOf(b) > allSteps.indexOf(a) ? b : a);

/**
 * A step's mark in the stepper. Every step up to the furthest one reached is done, so going back to an earlier step
 * keeps the ticks on the later ones; the open step itself isn't, and a step with a blocker needs attention.
 */
export function stepStatus(
  step: StepId,
  ctx: Parameters<typeof blockerOf>[1] & { current: StepId; reached: StepId },
): StepStatus {
  if (step === 'source') return ctx.connected ? 'done' : 'todo';
  if (!ctx.connected) return 'locked';
  if (blockerOf(step, ctx)) return 'attn';
  return step !== ctx.current && allSteps.indexOf(step) <= allSteps.indexOf(ctx.reached) ? 'done' : 'todo';
}

export type Blocker = 'source' | 'fold' | 'effort' | 'projectKeys' | 'projectsMissing' | 'columns';

/**
 * A re-proposal after a CSV's columns change, laid over the owner's draft: values the new columns bring (types,
 * states, people, projects) come from the proposal, but each one the owner already mapped keeps their choice, and
 * every other choice (effort, scope, fold, fields) stays as it was.
 */
export function mergeProposal(current: ImportMapping, proposed: ImportMapping): ImportMapping {
  const review = proposed.statusesToReview ?? [];
  const states = { ...keepChosen(current.states, proposed.states) };
  for (const id of review) if (current.states?.[id]) states[id] = current.states[id];
  return {
    ...current,
    csv: proposed.csv,
    projects: keepChosen(current.projects, proposed.projects),
    people: keepChosen(current.people, proposed.people),
    types: keepChosen(current.types, proposed.types),
    priorities: keepChosen(current.priorities, proposed.priorities),
    states,
    statusesToReview: review.filter((id) => !current.states?.[id]),
  };
}

/** The proposal's keys (what the source holds now), each with the owner's value where they had one. */
function keepChosen<T>(chosen: Record<string, T> | undefined, proposed: Record<string, T> | undefined): Record<string, T> {
  return Object.fromEntries(Object.entries(proposed ?? {}).map(([id, value]) => [id, chosen?.[id] ?? value]));
}

/** A CSV without a points column has nothing to convert, so Effort needs no answer. */
export function effortNeeded(mapping: ImportMapping | undefined) {
  return !(mapping?.csv && !mapping.csv.points);
}

/** Why a step can't be left yet, or null. The footer shows it next to the disabled primary. */
export function blockerOf(
  step: StepId,
  ctx: { connected: boolean; mapping?: ImportMapping; plan?: ImportPlan; decided: Decisions; description?: SourceDescription },
): Blocker | null {
  switch (step) {
    case 'source':
      return ctx.connected ? null : 'source';
    case 'projects':
      if (ctx.plan?.projectKeysTaken?.length) return 'projectKeys';
      if (ctx.plan?.projectsMissing?.length) return 'projectsMissing';
      return null;
    case 'columns':
      return openQuestions(ctx.description, ctx.mapping).length ? 'columns' : null;
    case 'hierarchy':
      return ctx.decided.fold ? null : 'fold';
    case 'effort':
      return ctx.decided.effort || !effortNeeded(ctx.mapping) ? null : 'effort';
    default:
      return null;
  }
}

/** Steps that still need the owner, in step order: the review step and the rail list them as links. */
export function openDecisions(steps: StepId[], ctx: Parameters<typeof blockerOf>[1]) {
  return steps.filter((s) => s !== 'source' && blockerOf(s, ctx) !== null);
}

/** Change since the last edit for the rail's third column; null when unchanged or unknown. */
export function delta(current: number | undefined, previous: number | undefined) {
  if (current === undefined || previous === undefined || current === previous) return null;
  return current - previous;
}

/** One bar per commit run, oldest first: created, updated, and whether it failed (design guide: sparkline). */
export interface SparkBar {
  n: number;
  created: number;
  updated: number;
  failed: boolean;
}

export function sparkBars(runs: ImportRunResponse[], max = 14): SparkBar[] {
  return runs
    .filter((r) => r.kind === 'commit')
    .sort((a, b) => a.createdAt.localeCompare(b.createdAt))
    .map((r, i) => ({ n: i + 1, created: r.counts?.issues ?? 0, updated: r.counts?.updated ?? 0, failed: r.state === 'failed' }))
    .slice(-max);
}

export const runPhases = ['read', 'issues', 'comments', 'attachments', 'history'] as const;
export type RunPhase = (typeof runPhases)[number];

/** Where a commit is, from its counts: the pipeline writes issues, then comments, attachments and history. */
export function phaseOf(run: Pick<ImportRunResponse, 'state' | 'counts'>): RunPhase {
  const c = run.counts;
  if (!c || run.state === 'queued') return 'read';
  if (c.changes || c.sourceChanges) return 'history';
  if (c.attachments || c.attachmentsMissing) return 'attachments';
  if (c.comments) return 'comments';
  return c.issues || c.alreadyImported ? 'issues' : 'read';
}

export type Match = 'email' | 'name' | 'none' | 'bot';

/** How the proposed target was found, for the People step's chip. */
export function matchOf(person: SourcePerson, target: PersonTarget | undefined, members: MemberResponse[]): Match {
  if (person.bot) return 'bot';
  if (target?.action !== 'member') return 'none';
  const member = members.find((m) => m.id === target.memberId);
  const email = person.email?.toLowerCase();
  return email && member?.email?.toLowerCase() === email ? 'email' : 'name';
}

/** Counts of what the People step decided, for the rail and the review. */
export function peopleCounts(mapping: ImportMapping | undefined) {
  const targets = Object.values(mapping?.people ?? {});
  return {
    placeholders: targets.filter((p) => p.action === 'placeholder').length,
    invites: targets.filter((p) => p.action === 'invite').length,
    skipped: targets.filter((p) => p.action === 'skip').length,
  };
}

/** Bytes in the user's locale: "3.4 GB". */
export function formatBytes(bytes: number, locale: string) {
  const units = ['B', 'kB', 'MB', 'GB', 'TB'];
  let value = bytes;
  let unit = 0;
  while (value >= 1000 && unit < units.length - 1) {
    value /= 1000;
    unit++;
  }
  return `${new Intl.NumberFormat(locale, { maximumFractionDigits: unit ? 1 : 0 }).format(value)} ${units[unit]}`;
}

/**
 * Types with the same name in several projects (Jira's team-managed projects each have their own "Task") show as one row;
 * a choice applies to every id in the row.
 */
export function groupTypesByName<T extends { id: string; name: string; project?: string | null }>(types: T[]): { name: string; ids: string[]; projects: string[] }[] {
  const rows = new Map<string, { name: string; ids: string[]; projects: string[] }>();
  for (const type of types) {
    const key = type.name.trim().toLowerCase();
    const row = rows.get(key) ?? { name: type.name, ids: [], projects: [] };
    row.ids.push(type.id);
    if (type.project && !row.projects.includes(type.project)) row.projects.push(type.project);
    rows.set(key, row);
  }
  return [...rows.values()];
}
