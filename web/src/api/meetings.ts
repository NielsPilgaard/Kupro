import { useMutation, useQuery, useQueryClient, type Query } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { useToast } from '../components/Toasts';
import {
  addMeetingAudioMutation,
  addMeetingTranscriptMutation,
  askForAiHoursMutation,
  getMeetingOptions,
  getMeetingSettingsOptions,
  listMeetingProposalsOptions,
  reviewMeetingProposalsMutation,
  startMeetingMutation,
  undoMeetingMutation,
  undoMeetingProposalMutation,
  updateMeetingMutation,
  updateMeetingSettingsMutation,
} from './gen/@tanstack/react-query.gen';
import type { ProposalResponse, ProposalReview } from './gen/types.gen';
import { isIssueList } from './issues';

const meetingOps = ['listMeetings', 'getMeeting', 'getMeetingTranscript', 'listMeetingProposals', 'getMeetingSettings'];
const opOf = (q: Query) => (q.queryKey[0] as { _id?: string } | undefined)?._id ?? '';

/** Meetings, proposals and settings; also what realtime `meetings` events refetch. */
export const isMeetingQuery = (q: Query) => meetingOps.includes(opOf(q));

/** Applying or undoing changes issues too, so lists, details and feeds refetch with the meeting (task 015). */
function useRefresh() {
  const qc = useQueryClient();
  return () => {
    void qc.invalidateQueries({
      predicate: (q) => isMeetingQuery(q) || isIssueList(q) || ['getIssue', 'listIssueActivity'].includes(opOf(q)),
    });
  };
}

function useFailed() {
  const toast = useToast();
  const { t } = useTranslation();
  return (error: unknown) => {
    const { code, detail } = (error ?? {}) as { code?: string; detail?: string };
    toast.error(code === 'ai_daily_limit' ? t('meeting.dailyLimit') : (detail ?? t('meeting.failed')));
  };
}

export const useMeeting = (workspace: string, id: string) => useQuery(getMeetingOptions({ path: { workspace, id } }));

export const useProposals = (workspace: string, id: string) => useQuery(listMeetingProposalsOptions({ path: { workspace, id } }));

/** `fresh` refetches whenever the caller mounts, for a view that must not act on a cached answer. */
export const useMeetingSettings = (workspace: string, { fresh = false }: { fresh?: boolean } = {}) =>
  useQuery({ ...getMeetingSettingsOptions({ path: { workspace } }), ...(fresh ? { refetchOnMount: 'always' as const } : {}) });

/**
 * Ask Kupro for more AI hours (task 043): one click sends it, a note can follow. The usage on meeting settings and the
 * AI page carries the request's state, so both refetch.
 */
export function useAskForHours(workspace: string) {
  const qc = useQueryClient();
  const m = useMutation({
    ...askForAiHoursMutation(),
    onSettled: () => void qc.invalidateQueries({ predicate: (q) => ['getMeetingSettings', 'getAiStatus'].includes(opOf(q)) }),
  });
  return { ...m, ask: (note?: string) => m.mutateAsync({ path: { workspace }, body: note ? { note } : {} }) };
}

export function useStartMeeting() {
  return useMutation({ ...startMeetingMutation(), onError: useFailed() });
}

export function useUpdateMeeting(workspace: string, id: string) {
  const refresh = useRefresh();
  const m = useMutation({
    ...updateMeetingMutation(),
    onSuccess: refresh,
    onError: useFailed(),
  });
  return (body: Parameters<typeof m.mutate>[0]['body']) => m.mutate({ path: { workspace, id }, body });
}

export function useSay() {
  const refresh = useRefresh();
  return useMutation({
    ...addMeetingTranscriptMutation(),
    onSuccess: refresh,
    onError: useFailed(),
  });
}

/**
 * One utterance of browser audio (WAV); the server transcribes it and proposes like for text. `onStop` runs when the
 * server won't take more audio: the meeting hours are used up (task 017), Kupro's limit for today is reached, or the meeting hit its time limit.
 */
export function useSendAudio(workspace: string, id: string, onStop: () => void) {
  const refresh = useRefresh();
  const failed = useFailed();
  const m = useMutation({
    ...addMeetingAudioMutation(),
    onSuccess: refresh,
    onError: (error) => {
      const code = (error as { code?: string } | null)?.code;
      if (code === 'meeting_budget_spent' || code === 'ai_daily_limit' || code === 'meeting_time_limit' || code === 'meeting_not_live') {
        onStop();
        refresh();
      }
      failed(error);
    },
  });
  // The endpoint reads the raw request body (browser-only, not in the generated types), so the Blob goes as-is.
  return (wav: Blob) =>
    m.mutate({
      path: { workspace, id },
      body: wav,
      headers: { 'Content-Type': 'audio/wav' },
      bodySerializer: null,
    } as unknown as Parameters<typeof m.mutate>[0]);
}

export function useReview(workspace: string, id: string) {
  const refresh = useRefresh();
  const failed = useFailed();
  const m = useMutation({
    ...reviewMeetingProposalsMutation(),
    onSuccess: (results) => {
      refresh();
      const error = results.find((r) => r.error)?.error;
      if (error) failed(error);
    },
    onError: failed,
  });
  return {
    review: (items: ProposalReview[]) => m.mutate({ path: { workspace, id }, body: { items } }),
    pending: m.isPending,
  };
}

export function useUndo(workspace: string, id: string) {
  const refresh = useRefresh();
  const failed = useFailed();
  const toast = useToast();
  const { t } = useTranslation();
  // Undoing a new issue deletes it, and it then has no link. One that still has it was changed since (task 060 §4).
  const undone = (proposals: ProposalResponse[]) => {
    refresh();
    for (const p of proposals) {
      if (p.operation === 'createIssue' && p.status === 'undone' && p.issue) toast.info(t('meeting.canceledInstead', { key: p.issue.key }));
    }
  };
  const one = useMutation({
    ...undoMeetingProposalMutation(),
    onSuccess: (proposal) => undone([proposal]),
    onError: failed,
  });
  const all = useMutation({
    ...undoMeetingMutation(),
    onSuccess: (results) => undone(results.map((r) => r.proposal)),
    onError: failed,
  });
  return {
    undo: (proposalId: string) => one.mutate({ path: { workspace, id, proposalId } }),
    undoAll: () => all.mutate({ path: { workspace, id } }),
  };
}

export function useUpdateMeetingSettings(workspace: string) {
  const refresh = useRefresh();
  const m = useMutation({
    ...updateMeetingSettingsMutation(),
    onSuccess: refresh,
    onError: useFailed(),
  });
  return (body: Parameters<typeof m.mutate>[0]['body']) => m.mutate({ path: { workspace }, body });
}
