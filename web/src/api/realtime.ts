import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr';
import { useQuery, useQueryClient, type Query } from '@tanstack/react-query';
import { useEffect, useRef } from 'react';
import { useTranslation } from 'react-i18next';
import { getAccessToken } from '../auth/auth';
import { useToast } from '../components/Toasts';
import { getIssueQueryKey, getMeOptions, listIssueActivityQueryKey } from './gen/@tanstack/react-query.gen';
import type { IssueDetail, IssueSummary, Surface } from './gen/types.gen';
import { dropIssues, isIssueList, isMilestoneSearch, mapList, useCloseDeleted, useMembers, type IssueList } from './issues';
import { isMeetingQuery } from './meetings';

/** Server pushes from the workspace hub (task 012); shapes mirror WorkspaceHub.cs. */
interface IssuesEvent {
  items: IssueSummary[];
  created: boolean;
  actorId: string;
  via: Surface;
}

interface IssuesDeletedEvent {
  keys: string[];
  actorId: string;
  via: Surface;
}

interface ChangedEvent {
  topic: 'issue' | 'sprints' | 'plan' | 'meetings';
  issueKey: string | null;
  actorId: string;
  via: Surface;
}

const HUB = '/api/v1/realtime';
const idOf = (q: Query) => (q.queryKey[0] as { _id?: string } | undefined)?._id ?? '';
const byOperation = (...ids: string[]) => ({ predicate: (q: Query) => ids.includes(idOf(q)) });

/**
 * Keeps the open workspace live: changed issues patch every cached list in place, other changes refetch what they
 * touch. The server wins: when someone else changes the issue open in the panel, a toast says who and how.
 */
export function useRealtime(workspace: string, openIssue: string | undefined) {
  const qc = useQueryClient();
  const toast = useToast();
  const { t } = useTranslation();
  const { data: members } = useMembers(workspace);
  const { data: me } = useQuery(getMeOptions());
  const closeDeleted = useCloseDeleted();

  // Handlers read the latest values through a ref, so the connection isn't rebuilt when they change.
  const latest = useRef({ members, me, openIssue, t, toast, closeDeleted });
  useEffect(() => {
    latest.current = { members, me, openIssue, t, toast, closeDeleted };
  });

  useEffect(() => {
    const isMe = (actorId: string) => {
      const { members, me } = latest.current;
      return members?.some((m) => m.id === actorId && m.kind === 'human' && m.email === me?.email) ?? false;
    };
    const touched = (key: string, actorId: string, via: Surface) => {
      void qc.invalidateQueries({ queryKey: getIssueQueryKey({ path: { workspace, key } }) });
      void qc.invalidateQueries({ queryKey: listIssueActivityQueryKey({ path: { workspace, key } }) });
      const { members, openIssue, t, toast } = latest.current;
      const actor = members?.find((m) => m.id === actorId);
      if (key === openIssue && actor && !isMe(actorId)) {
        toast.info(t('realtime.changed', { key, name: actor.name, via: t(`feed.surface.${via}`) }));
      }
    };

    const connection = new HubConnectionBuilder()
      .withUrl(HUB, { accessTokenFactory: async () => (await getAccessToken()) ?? '' })
      .withAutomaticReconnect()
      .configureLogging(LogLevel.Warning)
      .build();

    connection.on('issues', (e: IssuesEvent) => {
      const changed = new Map(e.items.map((i) => [i.id, i]));
      qc.setQueriesData<IssueList>({ predicate: isIssueList }, (list) =>
        list ? mapList(list, (items) => items.map((i) => changed.get(i.id) ?? i)) : list,
      );
      // A change may move issues in or out of filtered lists. Skip only while this tab has an issue mutation pending
      // (its own refetch follows when it settles); the same user in another tab must still refetch.
      const ownPending = qc.isMutating({ predicate: (m) => m.meta?.refetchesIssueLists === true }) > 0;
      if (e.created || !isMe(e.actorId) || !ownPending) void qc.invalidateQueries({ predicate: isIssueList });
      for (const item of e.items) touched(item.key, e.actorId, e.via);
      void qc.invalidateQueries(byOperation('getPlan', 'listSprints', 'getSprint', 'getSprintReview', 'getSprintBurndown'));
    });

    connection.on('issuesDeleted', (e: IssuesDeletedEvent) => {
      const { members, openIssue, t, toast, closeDeleted } = latest.current;
      // The panel can be open on an import's old key; what it shows has the real one.
      const shown = openIssue && (qc.getQueryData<IssueDetail>(getIssueQueryKey({ path: { workspace, key: openIssue } }))?.key ?? openIssue.toUpperCase());
      const key = e.keys.find((k) => k === shown);
      if (key && openIssue) {
        closeDeleted([...e.keys, openIssue]);
        const actor = members?.find((m) => m.id === e.actorId);
        if (actor && !isMe(e.actorId)) toast.info(t('realtime.deleted', { key, name: actor.name }));
      }
      dropIssues(qc, workspace, e.keys);
    });

    connection.on('changed', (e: ChangedEvent) => {
      if (e.topic === 'issue' && e.issueKey) touched(e.issueKey, e.actorId, e.via);
      // No key: a whole batch changed (an import), so lists refetch rather than each issue being pushed.
      if (e.topic === 'issue' && !e.issueKey) void qc.invalidateQueries({ predicate: isIssueList });
      // Relations feed the plan's dependencies.
      if (e.topic === 'issue') void qc.invalidateQueries(byOperation('getPlan'));
      if (e.topic === 'sprints') void qc.invalidateQueries(byOperation('listSprints', 'getSprint', 'getPlan', 'getSprintReview', 'getSprintBurndown'));
      if (e.topic === 'plan') {
        void qc.invalidateQueries(byOperation('getPlan', 'listMilestones', 'getProjectCapacity'));
        void qc.invalidateQueries({ predicate: isMilestoneSearch });
      }
      if (e.topic === 'meetings') void qc.invalidateQueries({ predicate: isMeetingQuery });
    });

    // Events missed while disconnected are gone; refetch everything that is on screen.
    connection.onreconnected(() => {
      void connection.invoke('Join', workspace);
      void qc.invalidateQueries();
    });

    connection
      .start()
      .then(() => connection.invoke('Join', workspace))
      .catch(() => {
        // Offline or stopped while starting (React strict mode): the app works without push, queries still refetch.
      });
    return () => void connection.stop();
  }, [workspace, qc]);
}
