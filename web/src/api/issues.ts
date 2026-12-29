import {
  keepPreviousData,
  useInfiniteQuery,
  useMutation,
  useQuery,
  useQueryClient,
  type QueryClient,
} from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { useToast } from '../components/Toasts';
import { projectKeyOf } from '../lib/issues';
import { dropIssues, inWorkspace, listItems, useChange, useIssueChange, type IssueFilters, type IssueList } from './changes';
import {
  createIssueMutation,
  deleteIssueMutation,
  getIssueOptions,
  listIssuesInfiniteOptions,
  listIssuesOptions,
  listMembersOptions,
  moveIssueMutation,
  updateIssueMutation,
} from './gen/@tanstack/react-query.gen';
import { listIssues } from './gen/sdk.gen';
import type {
  IssueDetail,
  IssuePage,
  IssueState,
  IssueSummary,
  MemberRef,
  UpdateIssueRequest,
} from './gen/types.gen';

export { listItems, type IssueFilters } from './changes';

/** The API can't read the search: a filter value it doesn't know, or a milestone that is missing or ambiguous. */
export const isBadSearch = (error: unknown) => (error as { status?: number } | null)?.status === 400;

export function useIssues(workspace: string, query: IssueFilters) {
  return useQuery({
    ...listIssuesOptions({ path: { workspace }, query: { limit: 200, ...query } }),
    // Retrying a bad search would only show why seconds later.
    retry: (failures, error) => !isBadSearch(error) && failures < 3,
  });
}

/** Search as you type: the previous matches stay until the next arrive. */
export function useIssueSearch(workspace: string, q: string, enabled: boolean) {
  return useQuery({
    ...listIssuesOptions({ path: { workspace }, query: { q, limit: 20 } }),
    enabled,
    placeholderData: keepPreviousData,
    retry: (failures, error) => !isBadSearch(error) && failures < 3,
  });
}

/**
 * Every page, for views whose totals must cover all matches (My Issues). Same key and shape as a single page, so list
 * invalidation and optimistic updates apply unchanged.
 */
export function useAllIssues(workspace: string, query: IssueFilters) {
  const options = { path: { workspace }, query: { limit: 200, ...query } };
  return useQuery({
    ...listIssuesOptions(options),
    queryFn: async ({ signal }): Promise<IssuePage> => {
      const items: IssueSummary[] = [];
      let cursor: string | undefined;
      do {
        const { data } = await listIssues({ ...options, query: { ...options.query, cursor }, signal, throwOnError: true });
        items.push(...data.items);
        cursor = data.nextCursor ?? undefined;
      } while (cursor);
      return { items, nextCursor: null };
    },
  });
}

/** Options for one state's issues, a page at a time; also the key a handler reads the loaded pages back from. */
export const stateIssuesOptions = (workspace: string, query: IssueFilters, state: IssueState) => ({
  ...listIssuesInfiniteOptions({ path: { workspace }, query: { limit: 50, ...query, state: [state] } }),
  // An object page param merges into the query; the first page simply has no cursor.
  initialPageParam: { path: { workspace }, query: {} },
  getNextPageParam: (last: IssuePage) => last.nextCursor ?? undefined,
});

/** Board columns and list groups page per state, so each one is complete up to where it has scrolled. */
export function useStateIssues(workspace: string, query: IssueFilters, state: IssueState) {
  return useInfiniteQuery(stateIssuesOptions(workspace, query, state));
}

/** Loaded items of a state's pages, read outside render (drag and keyboard handlers). */
export function loadedStateIssues(qc: QueryClient, workspace: string, query: IssueFilters, state: IssueState) {
  return listItems(qc.getQueryData(stateIssuesOptions(workspace, query, state).queryKey)).filter((i) => i.state === state);
}

/**
 * Opens from the cached list row while the detail loads. `isPlaceholderData` means description, parent, children,
 * relations and createdBy are unknown, not empty.
 */
export function useIssue(workspace: string, key: string | null) {
  const qc = useQueryClient();
  return useQuery({
    ...getIssueOptions({ path: { workspace, key: key ?? '' } }),
    enabled: !!key,
    placeholderData: () => detailFromLists(qc, workspace, key ?? ''),
    // Not found is an answer (perhaps "deleted by Anna"): retrying would only show it seconds later.
    retry: (failures, error) => (error as { code?: string }).code !== 'issue_not_found' && failures < 3,
  });
}

function detailFromLists(qc: QueryClient, workspace: string, key: string): IssueDetail | undefined {
  const rows = qc
    .getQueriesData<IssueList>({ predicate: inWorkspace(workspace) })
    .flatMap(([, list]) => listItems(list))
    .filter((i) => i.key === key);
  if (rows.length === 0) return undefined;
  // An inactive list can be minutes old, so take the newest copy.
  const row = rows.reduce((a, b) => (Date.parse(b.updatedAt) > Date.parse(a.updatedAt) ? b : a));
  return {
    ...row,
    projectKey: projectKeyOf(key),
    description: null,
    parent: null,
    childEffort: null,
    children: [],
    relations: [],
    createdBy: { id: '', name: '', kind: 'human' },
    completedAt: null,
  };
}

export function useMembers(workspace: string) {
  return useQuery({ ...listMembersOptions({ path: { workspace } }), staleTime: 60_000 });
}

/** Who can be assigned: people answer for the work (ADR-008), and a placeholder from an import is a person (ADR-019). */
export function isAssignable(member: { kind: string; status: string }) {
  return member.kind === 'human' && (member.status === 'active' || member.status === 'placeholder');
}

/** An issue's dates after a change, in lists and on the plan. */
function datesAfter(issue: Pick<IssueSummary, 'startDate' | 'dueDate'>, c: UpdateIssueRequest) {
  const after = (field: 'startDate' | 'dueDate') => (c.clear?.includes(field) ? null : (c[field] ?? issue[field]));
  return { startDate: after('startDate'), dueDate: after('dueDate') };
}

function applyChanges(issue: IssueSummary, c: UpdateIssueRequest, members: MemberRef[] | undefined, me: string | undefined): IssueSummary {
  const clear = new Set(c.clear ?? []);
  let labels = c.labels ?? issue.labels;
  if (c.addLabels) labels = [...new Set([...labels, ...c.addLabels.map((l) => l.trim().toLowerCase())])];
  if (c.removeLabels) labels = labels.filter((l) => !c.removeLabels!.includes(l));
  const assigneeId = c.assignee === 'me' ? me : c.assignee;
  return {
    ...issue,
    title: c.title ?? issue.title,
    type: c.type ?? issue.type,
    state: c.state ?? issue.state,
    priority: c.priority ?? issue.priority,
    effort: clear.has('effort') ? null : (c.effort ?? issue.effort),
    ...datesAfter(issue, c),
    assignee: clear.has('assignee')
      ? null
      : assigneeId
        ? (members?.find((m) => m.id === assigneeId) ?? issue.assignee)
        : issue.assignee,
    labels: [...labels].sort(),
  };
}

/** `onShown` runs once the change shows on every cached copy, before the server has answered. */
export function useUpdateIssue(workspace: string, me?: string, onShown?: () => void) {
  const toast = useToast();
  const { t } = useTranslation();
  const { data: members } = useMembers(workspace);
  return useIssueChange(updateIssueMutation(), {
    patch: ({ body }) => {
      const refs = members?.map((m) => ({ id: m.id, name: m.name, kind: m.kind }));
      return { issue: (i) => applyChanges(i, body, refs, me), card: (c) => ({ ...c, ...datesAfter(c, body) }) };
    },
    onShown,
    onFailed: (vars, error) => {
      // Only a description's draft sends the version that can be refused, and it says so itself.
      if ((error as { code?: string } | null)?.code === 'description_changed') return;
      toast.error(t('errors.updateFailed', { key: vars.path.key }));
    },
  });
}

/** Board move: the card lands in its new column and slot immediately; rank uses the server's midpoint rule. */
export function useMoveIssue() {
  const toast = useToast();
  const { t } = useTranslation();
  return useIssueChange(moveIssueMutation(), {
    patch: ({ body }) => ({
      issue: (i, rows) => {
        const rankOf = (key: string | null | undefined) => (key ? rows.find((r) => r.key === key)?.rank : undefined);
        const a = rankOf(body.after);
        const b = rankOf(body.before);
        return {
          ...i,
          state: body.state ?? i.state,
          rank: a !== undefined && b !== undefined ? (a + b) / 2 : a !== undefined ? a + 1 : b !== undefined ? b - 1 : i.rank,
        };
      },
    }),
    onFailed: (vars) => toast.error(t('errors.moveFailed', { key: vars.path.key })),
  });
}

/** Closes the issue panel if it still shows one of these. */
export function useCloseDeleted() {
  const navigate = useNavigate();
  return (keys: string[]) =>
    void navigate({
      to: '.',
      search: (prev: Record<string, unknown>) => (keys.some((k) => k.toUpperCase() === String(prev.issue).toUpperCase()) ? { ...prev, issue: undefined } : prev),
    });
}

/**
 * Deletes for good (task 060): no optimistic change and no Undo. Not found means someone else was first.
 * `openKey` is what the panel was opened with: typed in lower case, or an import's old key.
 */
export function useDeleteIssue(workspace: string, openKey: string) {
  const qc = useQueryClient();
  const toast = useToast();
  const { t } = useTranslation();
  const close = useCloseDeleted();
  const done = (key: string) => {
    close([key, openKey]);
    dropIssues(qc, workspace, [key, openKey]);
  };
  return useMutation({
    ...deleteIssueMutation(),
    onSuccess: (_data, vars) => {
      done(vars.path.key);
      toast.info(t('issue.delete.done', { key: vars.path.key }));
    },
    onError: (error, vars) => {
      if ((error as { code?: string } | null)?.code === 'issue_not_found') done(vars.path.key);
    },
  });
}

export function useCreateIssue() {
  const toast = useToast();
  const { t } = useTranslation();
  return useChange(
    {
      ...createIssueMutation(),
      onSuccess: (issue) => void toast.info(t('issue.created', { key: issue.key })),
      onError: () => void toast.error(t('errors.createFailed')),
    },
    (_vars, issue) => [issue ? { kind: 'issue', key: issue.key } : { kind: 'issueLists' }],
  );
}
