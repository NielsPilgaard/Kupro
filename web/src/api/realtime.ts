import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef } from 'react';
import { useTranslation } from 'react-i18next';
import { getAccessToken } from '../auth/auth';
import { useToast } from '../components/Toasts';
import { dropIssues, replaceIssues, reportEvent, type Change } from './changes';
import { getIssueQueryKey, getMeOptions } from './gen/@tanstack/react-query.gen';
import type { IssueDetail, IssueSummary, Surface } from './gen/types.gen';
import { useCloseDeleted, useMembers } from './issues';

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

function changeOf({ topic, issueKey }: ChangedEvent): Change {
  switch (topic) {
    case 'issue':
      // A relation, a decision or a comment. No key: a whole batch changed (an import).
      return issueKey ? { kind: 'relation', key: issueKey } : { kind: 'issueLists' };
    case 'sprints':
      return { kind: 'sprint' };
    case 'plan':
      return { kind: 'plan' };
    case 'meetings':
      return { kind: 'meeting' };
  }
}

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
    const report = (e: { actorId: string }, changes: Change[]) => reportEvent(qc, workspace, changes, isMe(e.actorId));
    const tellIfOpen = (key: string, actorId: string, via: Surface) => {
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
      replaceIssues(qc, workspace, e.items);
      report(e, e.items.map((i) => ({ kind: 'issue', key: i.key })));
      for (const item of e.items) tellIfOpen(item.key, e.actorId, e.via);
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
      report(e, [changeOf(e)]);
      if (e.topic === 'issue' && e.issueKey) tellIfOpen(e.issueKey, e.actorId, e.via);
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
