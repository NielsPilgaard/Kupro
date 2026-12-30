import { useMutation, useQueryClient, type InfiniteData, type MutationMeta, type Query, type QueryClient, type QueryKey, type UseMutationOptions } from '@tanstack/react-query';
import { projectKeyOf } from '../lib/issues';
import { getIssueQueryKey } from './gen/@tanstack/react-query.gen';
import type { IssueDetail, IssuePage, IssueSummary, ListIssuesData, PlanCard, PlanResponse } from './gen/types.gen';

/**
 * What a change in the workspace makes old (task 087), for this tab's own changes and for realtime events alike.
 * Nothing else names the queries to refetch after an issue, sprint, plan, time or meeting change.
 */
export type Change =
  /** An issue: every view that shows or counts issues. Without a key, any open issue may be the one. */
  | { kind: 'issue'; key?: string }
  /** A relation or a decision: the issue's own panel, the plan's dependencies, and searches by decision. */
  | { kind: 'relation'; key: string }
  | { kind: 'comment'; key: string }
  /** Many issues at once (an import), or which issues a search finds: open issues don't refetch. */
  | { kind: 'issueLists' }
  | { kind: 'sprint' }
  /** Milestones, capacity and hour budgets. */
  | { kind: 'plan' }
  /** Logged time: timesheets, the issue's time, and the plan's hour budgets. */
  | { kind: 'time' }
  | { kind: 'meeting' }
  /** A request for more AI hours: its state comes with the usage. */
  | { kind: 'aiHours' };

export type IssueFilters = NonNullable<ListIssuesData['query']>;

const partsOf = (q: Query) =>
  (q.queryKey[0] ?? {}) as { _id?: string; path?: { workspace?: string; key?: string }; query?: { q?: string } };
const opOf = (q: Query) => partsOf(q)._id ?? '';

const isIssueList = (q: Query) => opOf(q) === 'listIssues';

/** A list searched by a milestone's name (`due:<=milestone:"Workshop"`): it changes when the milestone does. */
const isMilestoneSearch = (q: Query) =>
  isIssueList(q) && /milestone:/i.test(partsOf(q).query?.q ?? '');

/** A list of issues with an open decision (`decision:open`): it changes when someone proposes or decides one. */
const isDecisionSearch = (q: Query) => isIssueList(q) && /decision:/i.test(partsOf(q).query?.q ?? '');

/** Issue keys repeat across workspaces, so another workspace's lists must not be read or patched. */
export const inWorkspace = (workspace: string) => (q: Query) =>
  isIssueList(q) && partsOf(q).path?.workspace === workspace;

/** A cached issue list: one page (`useIssues`) or the loaded pages of an infinite list (`useStateIssues`). */
export type IssueList = IssuePage | InfiniteData<IssuePage>;

export const listItems = (list: IssueList | undefined): IssueSummary[] =>
  !list ? [] : 'pages' in list ? list.pages.flatMap((p) => p.items) : list.items;

export function mapList(list: IssueList, map: (items: IssueSummary[]) => IssueSummary[]): IssueList {
  return 'pages' in list ? { ...list, pages: list.pages.map((p) => ({ ...p, items: map(p.items) })) } : { ...list, items: map(list.items) };
}

const issueDetails = ['getIssue', 'listIssueActivity'];
const sprintViews = ['listSprints', 'getSprint', 'getSprintReview', 'getSprintBurndown'];
const timeViews = ['listMyTime', 'getIssueTime', 'listTimeEntries', 'listTimeChanges'];
const meetingViews = ['listMeetings', 'getMeeting', 'getMeetingTranscript', 'listMeetingProposals', 'getMeetingSettings'];

function affects(change: Change, q: Query): boolean {
  const op = opOf(q);
  const ofIssue = (key?: string) => !key || partsOf(q).path?.key === key;
  switch (change.kind) {
    case 'issue':
      return isIssueList(q) || op === 'getPlan' || sprintViews.includes(op) || (issueDetails.includes(op) && ofIssue(change.key));
    case 'relation':
      return op === 'getPlan' || isDecisionSearch(q) || (issueDetails.includes(op) && ofIssue(change.key));
    case 'comment':
      return op === 'listIssueActivity' && ofIssue(change.key);
    case 'issueLists':
      return isIssueList(q) || op === 'getPlan';
    case 'sprint':
      return op === 'getPlan' || sprintViews.includes(op);
    case 'plan':
      return ['getPlan', 'listMilestones', 'getProjectCapacity'].includes(op) || isMilestoneSearch(q);
    case 'time':
      return op === 'getPlan' || timeViews.includes(op);
    case 'meeting':
      return meetingViews.includes(op);
    case 'aiHours':
      return ['getMeetingSettings', 'getAiStatus'].includes(op);
  }
}

type Report = { workspace: string; changes: Change[] };

/** What waits for this tab's pending change, whose refetch then covers it too. */
const waiting = new WeakMap<QueryClient, Report[]>();

/** Refetches what is on screen and marks the rest old. One call, so a query two changes affect is fetched once. */
function refresh(qc: QueryClient, reports: Report[]) {
  void qc.invalidateQueries({
    predicate: (q) => reports.some((r) => partsOf(q).path?.workspace === r.workspace && r.changes.some((c) => affects(c, q))),
  });
}

/** `shown` marks a change that already shows, before the server has answered. */
const tracked = { change: true };
const shownAtOnce = { shown: true };

/**
 * This tab's change has settled, applied or not: what waited for it may be a real change. While another one shows
 * ahead of the server, a refetch would take that back for a moment, so all of it waits for the last.
 */
function settle(qc: QueryClient, workspace: string, changes: Change[], self?: MutationMeta) {
  const reports = [...(waiting.get(qc) ?? []), { workspace, changes }];
  const ahead = qc.isMutating({ predicate: (m) => m.meta?.shown === true }) - (self?.shown ? 1 : 0);
  if (ahead > 0) {
    waiting.set(qc, reports);
    return;
  }
  waiting.delete(qc);
  refresh(qc, reports);
}

/**
 * A realtime event. The person's own waits while this tab has a change pending: refetching now would show the state
 * before that change, and its own refetch follows. The same person in another tab still gets it, then or at once.
 */
export function reportEvent(qc: QueryClient, workspace: string, changes: Change[], own: boolean) {
  const pending = own && qc.isMutating({ predicate: (m) => m.meta?.change === true }) > 0;
  if (pending) waiting.set(qc, [...(waiting.get(qc) ?? []), { workspace, changes }]);
  else refresh(qc, [{ workspace, changes }]);
}

/**
 * A mutation that reports what it changed once it settles. `changes` also gets the answer, for one that only tells
 * then; it is undefined when the mutation failed.
 */
export function useChange<TData, TError, TVars extends { path: { workspace: string } }, TContext = unknown>(
  options: UseMutationOptions<TData, TError, TVars, TContext>,
  changes: (vars: TVars, data: TData | undefined) => Change[],
) {
  const qc = useQueryClient();
  const meta = { ...options.meta, ...tracked };
  return useMutation({
    ...options,
    meta,
    onSettled: (...args) => {
      const [data, , vars] = args;
      settle(qc, vars.path.workspace, changes(vars, data), meta);
      return options.onSettled?.(...args);
    },
  });
}

/** `useChange` for work that isn't one mutation: several requests that belong together (voice). */
export function applyChange<T>(qc: QueryClient, workspace: string, changes: Change[], work: () => Promise<T>): Promise<T> {
  return qc
    .getMutationCache()
    .build<T, Error, void, unknown>(qc, { mutationFn: work, networkMode: 'always', meta: tracked, onSettled: () => settle(qc, workspace, changes) })
    .execute();
}

/** A change to one issue that shows at once on every cached copy, rolls back if it fails, and then refetches. */
export function useIssueChange<TData, TError, TVars extends { path: { workspace: string; key: string } }>(
  options: UseMutationOptions<TData, TError, TVars>,
  { patch, onShown, onFailed }: { patch(vars: TVars): Patch; onShown?(): void; onFailed(vars: TVars, error: TError): void },
) {
  const qc = useQueryClient();
  return useChange<TData, TError, TVars, Snapshot>(
    {
      mutationFn: options.mutationFn,
      meta: shownAtOnce,
      onMutate: async (vars) => {
        const snap = await snapshot(qc, vars.path.workspace, vars.path.key);
        patchEverywhere(qc, snap, vars.path.key, patch(vars));
        onShown?.();
        return snap;
      },
      onError: (error, vars, snap) => {
        restore(qc, snap);
        onFailed(vars, error);
      },
    },
    (vars) => [{ kind: 'issue', key: vars.path.key }],
  );
}

/** The workspace's cached issue lists and plans plus one detail, for rollback. */
type Snapshot = {
  lists: [QueryKey, IssueList | undefined][];
  plans: [QueryKey, PlanResponse | undefined][];
  detail?: IssueDetail;
  detailKey: readonly unknown[];
};

async function snapshot(qc: QueryClient, workspace: string, key: string): Promise<Snapshot> {
  const detailKey = getIssueQueryKey({ path: { workspace, key } });
  const lists = inWorkspace(workspace);
  const plans = (q: Query) => opOf(q) === 'getPlan' && partsOf(q).path?.workspace === workspace;
  await qc.cancelQueries({ predicate: (q) => lists(q) || plans(q) });
  await qc.cancelQueries({ queryKey: detailKey });
  return {
    lists: qc.getQueriesData<IssueList>({ predicate: lists }),
    plans: qc.getQueriesData<PlanResponse>({ predicate: plans }),
    detail: qc.getQueryData<IssueDetail>(detailKey),
    detailKey,
  };
}

function restore(qc: QueryClient, snap: Snapshot | undefined) {
  if (!snap) return;
  for (const [key, data] of [...snap.lists, ...snap.plans]) qc.setQueryData(key, data);
  qc.setQueryData(snap.detailKey, snap.detail);
}

/** How a change looks on the cached copies of an issue. */
export interface Patch {
  issue(issue: IssueSummary, lists: IssueSummary[]): IssueSummary;
  /** The plan's card for it; the server works out hours and health. */
  card?(card: PlanCard): PlanCard;
}

/** Applies a change to every cached copy of an issue, so the new state appears in the same frame (ADR-003). */
function patchEverywhere(qc: QueryClient, snap: Snapshot, key: string, { issue: patchIssue, card }: Patch) {
  const rows = snap.lists.flatMap(([, list]) => listItems(list));
  const patch = (i: IssueSummary) => patchIssue(i, rows);
  const original = rows.find((i) => i.key === key);
  const patched = original && patch(original);
  for (const [queryKey, list] of snap.lists) {
    if (!list) continue;
    const filter = (queryKey[0] as { query?: IssueFilters }).query ?? {};
    qc.setQueryData<IssueList>(queryKey, place(mapList(list, (items) => items.map((i) => (i.key === key ? patch(i) : i))), filter, patched));
  }
  // The detail shares every summary field except parentKey, which a patch never changes.
  if (snap.detail) qc.setQueryData<IssueDetail>(snap.detailKey, { ...snap.detail, ...patch(snap.detail as unknown as IssueSummary) });
  if (!card) return;
  for (const [queryKey, plan] of snap.plans) {
    if (!plan?.projects.some((p) => p.cards.some((c) => c.key === key))) continue;
    qc.setQueryData<PlanResponse>(queryKey, {
      ...plan,
      projects: plan.projects.map((p) => ({ ...p, cards: p.cards.map((c) => (c.key === key ? card(c) : c)) })),
    });
  }
}

/** Issues as the server now has them, in every list that shows them. */
export function replaceIssues(qc: QueryClient, workspace: string, issues: IssueSummary[]) {
  const changed = new Map(issues.map((i) => [i.id, i]));
  qc.setQueriesData<IssueList>({ predicate: inWorkspace(workspace) }, (list) =>
    list ? mapList(list, (items) => items.map((i) => changed.get(i.id) ?? i)) : list,
  );
}

/** Filters a state-filtered list can check on a summary; a list with any other filter waits for the refetch instead. */
const checkable = new Set(['state', 'project', 'sprint', 'sort', 'limit']);

/** A state change moves the issue between state-filtered lists (board columns, list groups) in the same frame. */
function place(list: IssueList, filter: IssueFilters, issue: IssueSummary | undefined): IssueList {
  if (!issue || !filter.state) return list;
  const fits = filter.state.includes(issue.state);
  const present = listItems(list).some((i) => i.key === issue.key);
  if (present && !fits) return mapList(list, (items) => items.filter((i) => i.key !== issue.key));
  if (present || !fits || !Object.keys(filter).every((k) => checkable.has(k))) return list;
  if (filter.project && !filter.project.includes(projectKeyOf(issue.key))) return list;
  if (filter.sprint && filter.sprint !== issue.sprintId) return list;
  // Prepending to the first page is enough: columns and groups sort what they show.
  return 'pages' in list
    ? { ...list, pages: list.pages.map((p, i) => (i === 0 ? { ...p, items: [issue, ...p.items] } : p)) }
    : { ...list, items: [issue, ...list.items] };
}

const deletedFrom = ['getPlan', ...sprintViews, 'listMeetingProposals'];

/**
 * Deleted issues leave every cached list at once; what else showed them refetches. Their own details only go stale:
 * fetching them again is a 404, which is for whoever opens the key next.
 */
export function dropIssues(qc: QueryClient, workspace: string, keys: string[]) {
  const gone = new Set(keys);
  qc.setQueriesData<IssueList>({ predicate: inWorkspace(workspace) }, (list) => (list ? mapList(list, (items) => items.filter((i) => !gone.has(i.key))) : list));
  const isGone = (q: Query) => issueDetails.includes(partsOf(q)._id ?? '') && gone.has(partsOf(q).path?.key ?? '');
  void qc.invalidateQueries({ predicate: isGone, refetchType: 'none' });
  // Any other open issue can have had them as a sub-issue or relation.
  void qc.invalidateQueries({ predicate: (q) => !isGone(q) && (isIssueList(q) || [...deletedFrom, ...issueDetails].includes(partsOf(q)._id ?? '')) });
}
