import { QueryClient, QueryClientProvider, useQuery, type QueryKey } from '@tanstack/react-query';
import { act, cleanup, renderHook, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { ToastProvider } from '../components/Toasts';
import i18n from '../i18n';
import { applyChange, reportEvent, type Change } from './changes';
import { client } from './client';
import {
  getAiStatusQueryKey,
  getIssueQueryKey,
  getIssueTimeQueryKey,
  getMeetingSettingsQueryKey,
  getPlanQueryKey,
  getSprintBurndownQueryKey,
  getSprintReviewQueryKey,
  listIssueActivityQueryKey,
  listIssuesInfiniteQueryKey,
  listIssuesQueryKey,
  listMeetingProposalsQueryKey,
  listMyTimeQueryKey,
  listProjectsQueryKey,
  listSprintsQueryKey,
} from './gen/@tanstack/react-query.gen';
import type { IssueDetail, IssuePage, IssueState, IssueSummary, PlanResponse } from './gen/types.gen';
import { useCreateIssue, useMoveIssue, useUpdateIssue } from './issues';
import { useReview, useSay } from './meetings';
import { useTimeWrites } from './time';

// Generated keys hold the base URL, so it is set before they are made.
client.setConfig({ baseUrl: 'http://test' });
const path = { workspace: 'acme' };
const query = { from: undefined, to: undefined, project: undefined };
const keys = {
  list: listIssuesQueryKey({ path, query: { limit: 200 } }),
  todo: listIssuesInfiniteQueryKey({ path, query: { limit: 50, state: ['todo'] } }),
  done: listIssuesInfiniteQueryKey({ path, query: { limit: 50, state: ['done'] } }),
  milestone: listIssuesQueryKey({ path, query: { q: 'due:<=milestone:"Workshop"' } }),
  decision: listIssuesQueryKey({ path, query: { q: 'decision:open' } }),
  issue: getIssueQueryKey({ path: { ...path, key: 'KUP-1' } }),
  activity: listIssueActivityQueryKey({ path: { ...path, key: 'KUP-1' } }),
  otherIssue: getIssueQueryKey({ path: { ...path, key: 'KUP-2' } }),
  sprints: listSprintsQueryKey({ path, query: { project: 'KUP' } }),
  review: getSprintReviewQueryKey({ path: { ...path, id: 's1' } }),
  burndown: getSprintBurndownQueryKey({ path: { ...path, id: 's1' }, query: { by: 'assignee' } }),
  plan: getPlanQueryKey({ path, query }),
  myTime: listMyTimeQueryKey({ path, query: { from: '2026-12-28', to: '2027-01-03' } }),
  issueTime: getIssueTimeQueryKey({ path: { ...path, key: 'KUP-1' } }),
  proposals: listMeetingProposalsQueryKey({ path: { ...path, id: 'm1' } }),
  usage: getMeetingSettingsQueryKey({ path }),
  aiStatus: getAiStatusQueryKey({ path }),
  projects: listProjectsQueryKey({ path }),
  otherWorkspace: listIssuesQueryKey({ path: { workspace: 'other' }, query: { limit: 200 } }),
} satisfies Record<string, QueryKey>;
type View = keyof typeof keys;

const lists: View[] = ['list', 'todo', 'done', 'milestone', 'decision'];
const issue: View[] = ['issue', 'activity'];
const sprints: View[] = ['sprints', 'review', 'burndown'];
const time: View[] = ['myTime', 'issueTime'];
const meeting: View[] = ['proposals', 'usage'];
const everythingAboutIssues: View[] = [...lists, ...issue, ...sprints, 'plan'];

const row = (key: string, state: IssueState = 'todo'): IssueSummary => ({
  id: key, key, type: 'feature', title: `Title of ${key}`, state, priority: 'none', assignee: null, parentKey: null, effort: 8, startDate: '2027-01-01',
  dueDate: '2027-01-31', labels: [], rank: 1, sprintId: null, createdAt: '2026-11-01T10:00:00Z', updatedAt: '2026-11-01T10:00:00Z', version: 1,
});
const detail = (key: string): IssueDetail => ({
  ...row(key), projectKey: 'KUP', description: null, parent: null, childEffort: null, children: [], relations: [],
  createdBy: { id: 'u1', name: 'Ada', kind: 'human' }, completedAt: null,
});
const page = (...items: IssueSummary[]): IssuePage => ({ items, nextCursor: null });
const plan = { projects: [{ key: 'KUP', cards: [row('KUP-1'), row('KUP-2')] }] } as unknown as PlanResponse;

let qc: QueryClient;
let answer: () => Response | Promise<Response>;

beforeEach(async () => {
  await i18n.changeLanguage('en');
  qc = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
  for (const key of Object.values(keys)) qc.setQueryData(key, {});
  const infinite = (p: IssuePage) => ({ pages: [p], pageParams: [''] });
  qc.setQueryData(keys.list, page(row('KUP-1'), row('KUP-2')));
  qc.setQueryData(keys.milestone, page());
  qc.setQueryData(keys.decision, page());
  qc.setQueryData(keys.otherWorkspace, page(row('KUP-1')));
  qc.setQueryData(keys.todo as QueryKey, infinite(page(row('KUP-1'), row('KUP-2'))));
  qc.setQueryData(keys.done as QueryKey, infinite(page()));
  qc.setQueryData(keys.issue, detail('KUP-1'));
  qc.setQueryData(keys.otherIssue, detail('KUP-2'));
  qc.setQueryData(keys.plan, plan);
  answer = () => Response.json({});
  client.setConfig({
    baseUrl: 'http://test',
    fetch: async (input: RequestInfo | URL) => ((input as Request).method === 'GET' ? Response.json([]) : answer()),
  });
});
afterEach(cleanup);

const stale = () => (Object.keys(keys) as View[]).filter((v) => qc.getQueryState(keys[v])?.isInvalidated).sort();
const sorted = (views: View[]) => [...new Set(views)].sort();
const wrapper = ({ children }: { children: ReactNode }) => (
  <QueryClientProvider client={qc}>
    <ToastProvider>{children}</ToastProvider>
  </QueryClientProvider>
);
const refused = () => Response.json({ status: 409 }, { status: 409 });
/** An answer the test gives when it is ready. */
function held() {
  let give!: (r: Response) => void;
  const response = new Promise<Response>((resolve) => (give = resolve));
  answer = () => response;
  return give;
}

describe('What a change makes old', () => {
  const table: [string, Change, View[]][] = [
    ['an issue', { kind: 'issue', key: 'KUP-1' }, everythingAboutIssues],
    ['an issue nobody named', { kind: 'issue' }, [...everythingAboutIssues, 'otherIssue']],
    ['a relation or a decision', { kind: 'relation', key: 'KUP-1' }, [...issue, 'plan', 'decision']],
    ['a comment', { kind: 'comment', key: 'KUP-1' }, ['activity']],
    ['many issues', { kind: 'issueLists' }, [...lists, 'plan']],
    ['a sprint', { kind: 'sprint' }, [...sprints, 'plan']],
    ['the plan', { kind: 'plan' }, ['plan', 'milestone']],
    ['time', { kind: 'time' }, [...time, 'plan']],
    ['a meeting', { kind: 'meeting' }, meeting],
    ['asking for AI hours', { kind: 'aiHours' }, ['usage', 'aiStatus']],
  ];

  it.each(table)('%s', (_name, change, views) => {
    reportEvent(qc, 'acme', [change], false);

    expect(stale()).toEqual(sorted(views));
  });
});

describe("The app's own changes, without realtime", () => {
  const body = { startDate: '2027-02-01' };
  const change = async <T,>(hook: () => T, run: (hook: T) => void) => {
    const { result } = renderHook(hook, { wrapper });
    act(() => run(result.current));
    await waitFor(() => expect(stale()).not.toEqual([]));
  };

  it('an update refreshes every view of the issue', async () => {
    await change(() => useUpdateIssue('acme'), (m) => m.mutate({ path: { ...path, key: 'KUP-1' }, body }));
    expect(stale()).toEqual(sorted(everythingAboutIssues));
  });

  it('so does a move on the board', async () => {
    await change(() => useMoveIssue(), (m) => m.mutate({ path: { ...path, key: 'KUP-1' }, body: { state: 'done' } }));
    expect(stale()).toEqual(sorted(everythingAboutIssues));
  });

  it('so does a new issue', async () => {
    answer = () => Response.json(detail('KUP-3'), { status: 201 });
    await change(() => useCreateIssue(), (m) => m.mutate({ path, body: { project: 'KUP', title: 'New' } }));
    expect(stale()).toEqual(sorted([...lists, ...sprints, 'plan']));
  });

  it('so does a meeting proposal, which can be about any issue', async () => {
    answer = () => Response.json([]);
    await change(() => useReview('acme', 'm1'), (m) => m.review([{ id: 'p1', approve: true }] as never));
    expect(stale()).toEqual(sorted([...everythingAboutIssues, 'otherIssue', ...meeting]));
  });

  it('what is said in a meeting touches issues only when it was applied at once', async () => {
    const said = (autoApplied: boolean) => () => Response.json({ text: '', proposals: [{ autoApplied }] });
    answer = said(false);
    const say = () => change(() => useSay(), (m) => m.mutate({ path: { ...path, id: 'm1' }, body: { text: 'KUP-1 is done' } as never }));
    await say();
    expect(stale()).toEqual(sorted(meeting));

    answer = said(true);
    await say();
    await waitFor(() => expect(stale()).toEqual(sorted([...everythingAboutIssues, 'otherIssue', ...meeting])));
  });

  it('so does voice, also when a command fails halfway', async () => {
    await expect(applyChange(qc, 'acme', [{ kind: 'issue' }], () => Promise.reject(new Error('second of two')))).rejects.toThrow();
    expect(stale()).toEqual(sorted([...everythingAboutIssues, 'otherIssue']));
  });

  it('logging, editing and deleting time refreshes the plan', async () => {
    const entry = { path: { ...path, id: 't1' } };
    const writes: ((m: ReturnType<typeof useTimeWrites>) => void)[] = [
      (m) => m.log.mutate({ path, body: { issue: 'KUP-1', minutes: 60, date: '2026-12-29', note: null, state: null } }),
      (m) => m.update.mutate({ ...entry, body: { minutes: 30 } as never }),
      (m) => m.remove.mutate(entry),
    ];
    for (const write of writes) {
      for (const v of [...time, 'plan'] as View[]) qc.setQueryData(keys[v] as QueryKey, v === 'plan' ? plan : {});
      await change(() => useTimeWrites(), write);
      expect(stale()).toEqual(sorted([...time, 'plan']));
    }
  });

  it('time that closes the issue refreshes the issue too', async () => {
    await change(() => useTimeWrites(), (m) => m.log.mutate({ path, body: { issue: 'KUP-1', minutes: 60, date: '2026-12-29', note: null, state: 'done' } }));
    expect(stale()).toEqual(sorted([...everythingAboutIssues, ...time]));
  });
});

describe('An issue change shows at once', () => {
  const states = (key: QueryKey) => qc.getQueryData<{ pages: IssuePage[] }>(key)!.pages.flatMap((p) => p.items.map((i) => i.key));
  const cardOf = (key: string) => qc.getQueryData<PlanResponse>(keys.plan)!.projects[0]!.cards.find((c) => c.key === key);

  it('new dates reach lists, the open issue and the plan, and roll back when refused', async () => {
    const give = held();
    const shown = { count: 0 };
    const { result } = renderHook(() => useUpdateIssue('acme', undefined, () => shown.count++), { wrapper });
    act(() => result.current.mutate({ path: { ...path, key: 'KUP-1' }, body: { startDate: '2027-02-01', clear: ['dueDate'] } }));

    const dates = { startDate: '2027-02-01', dueDate: null };
    await waitFor(() => expect(cardOf('KUP-1')).toMatchObject(dates));
    expect(qc.getQueryData(keys.issue)).toMatchObject(dates);
    expect(qc.getQueryData<IssuePage>(keys.list)!.items[0]).toMatchObject(dates);
    expect(cardOf('KUP-2')).toEqual(row('KUP-2'));
    expect(qc.getQueryData<IssuePage>(keys.otherWorkspace)!.items[0]).toEqual(row('KUP-1'));
    expect(shown.count).toBe(1);
    expect(stale()).toEqual([]);

    await act(async () => give(refused()));
    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(qc.getQueryData(keys.plan)).toEqual(plan);
    expect(qc.getQueryData(keys.issue)).toEqual(detail('KUP-1'));
    expect(qc.getQueryData<IssuePage>(keys.list)!.items[0]).toEqual(row('KUP-1'));
    // Refused can mean someone else was first, so what was rolled back is fetched again.
    expect(stale()).toEqual(sorted(everythingAboutIssues));
  });

  it('a moved card changes column, and goes back when refused', async () => {
    const give = held();
    const { result } = renderHook(() => useMoveIssue(), { wrapper });
    act(() => result.current.mutate({ path: { ...path, key: 'KUP-1' }, body: { state: 'done' } }));

    await waitFor(() => expect(states(keys.done)).toEqual(['KUP-1']));
    expect(states(keys.todo)).toEqual(['KUP-2']);

    await act(async () => give(refused()));
    await waitFor(() => expect(states(keys.todo)).toEqual(['KUP-1', 'KUP-2']));
    expect(states(keys.done)).toEqual([]);
  });
});

describe('Realtime events while a change is pending', () => {
  const event: Change[] = [{ kind: 'issue', key: 'KUP-2' }];

  it("one's own waits, then everything is fetched once", async () => {
    const give = held();
    const fetches: Record<string, number> = {};
    const views: View[] = ['list', 'issue', 'otherIssue', 'plan', 'sprints'];
    const { result } = renderHook(
      () => {
        for (const v of views)
          // eslint-disable-next-line react-hooks/rules-of-hooks -- a fixed list
          useQuery({ queryKey: keys[v] as QueryKey, queryFn: () => ((fetches[v] = (fetches[v] ?? 0) + 1), qc.getQueryData(keys[v] as QueryKey)) });
        return useMoveIssue();
      },
      { wrapper },
    );
    act(() => result.current.mutate({ path: { ...path, key: 'KUP-1' }, body: { state: 'done' } }));
    await waitFor(() => expect(result.current.isPending).toBe(true));
    act(() => reportEvent(qc, 'acme', [{ kind: 'issue', key: 'KUP-1' }], true));
    // The same person, in another tab.
    act(() => reportEvent(qc, 'acme', event, true));
    expect(fetches).toEqual({});

    await act(async () => give(Response.json(detail('KUP-1'))));
    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(fetches).toEqual({ list: 1, issue: 1, otherIssue: 1, plan: 1, sprints: 1 });
  });

  it('two moves at once: the first to settle leaves the second where it was dropped', async () => {
    const { result } = renderHook(() => ({ one: useMoveIssue(), two: useMoveIssue() }), { wrapper });
    const giveOne = held();
    act(() => result.current.one.mutate({ path: { ...path, key: 'KUP-1' }, body: { state: 'done' } }));
    await act(() => new Promise((r) => setTimeout(r, 10)));
    const giveTwo = held();
    act(() => result.current.two.mutate({ path: { ...path, key: 'KUP-2' }, body: { state: 'done' } }));
    await act(() => new Promise((r) => setTimeout(r, 10)));

    await act(async () => giveOne(Response.json({})));
    await waitFor(() => expect(result.current.one.isSuccess).toBe(true));
    expect(stale()).toEqual([]);

    await act(async () => giveTwo(Response.json({})));
    await waitFor(() => expect(stale()).toEqual(sorted([...everythingAboutIssues, 'otherIssue'])));
  });

  it("someone else's refetches at once", async () => {
    const give = held();
    const { result } = renderHook(() => useMoveIssue(), { wrapper });
    act(() => result.current.mutate({ path: { ...path, key: 'KUP-1' }, body: { state: 'done' } }));
    await waitFor(() => expect(result.current.isPending).toBe(true));

    reportEvent(qc, 'acme', event, false);
    expect(stale()).toContain('plan');
    await act(async () => give(Response.json({})));
  });

  it('without a pending change nothing waits', () => {
    reportEvent(qc, 'acme', event, true);
    expect(stale()).toEqual(sorted([...lists, 'otherIssue', ...sprints, 'plan']));
  });
});
