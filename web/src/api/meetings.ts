import { useMutation, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { useToast } from '../components/Toasts';
import { useChange, type Change } from './changes';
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
import type { ProposalResponse, ProposalReview, TranscriptResult } from './gen/types.gen';

const meeting: Change = { kind: 'meeting' };
/** Applying or undoing changes issues too (task 015). */
const meetingAndIssues = (): Change[] => [meeting, { kind: 'issue' }];
/** What was said proposes changes; in full auto the confident ones are applied at once. */
const afterSaying = (_vars: unknown, heard: TranscriptResult | undefined) => (heard?.proposals.some((p) => p.autoApplied) ? meetingAndIssues() : [meeting]);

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
  const m = useChange(askForAiHoursMutation(), () => [{ kind: 'aiHours' }]);
  return { ...m, ask: (note?: string) => m.mutateAsync({ path: { workspace }, body: note ? { note } : {} }) };
}

export function useStartMeeting() {
  return useMutation({ ...startMeetingMutation(), onError: useFailed() });
}

export function useUpdateMeeting(workspace: string, id: string) {
  const m = useChange({ ...updateMeetingMutation(), onError: useFailed() }, () => [meeting]);
  return (body: Parameters<typeof m.mutate>[0]['body']) => m.mutate({ path: { workspace, id }, body });
}

export function useSay() {
  return useChange({ ...addMeetingTranscriptMutation(), onError: useFailed() }, afterSaying);
}

/**
 * One utterance of browser audio (WAV); the server transcribes it and proposes like for text. `onStop` runs when the
 * server won't take more audio: the meeting hours are used up (task 017), Kupro's limit for today is reached, or the meeting hit its time limit.
 */
export function useSendAudio(workspace: string, id: string, onStop: () => void) {
  const failed = useFailed();
  const m = useChange(
    {
      ...addMeetingAudioMutation(),
      onError: (error) => {
        const code = (error as { code?: string } | null)?.code;
        if (code === 'meeting_budget_spent' || code === 'ai_daily_limit' || code === 'meeting_time_limit' || code === 'meeting_not_live') {
          onStop();
        }
        failed(error);
      },
    },
    afterSaying,
  );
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
  const failed = useFailed();
  const m = useChange(
    {
      ...reviewMeetingProposalsMutation(),
      onSuccess: (results) => {
        const error = results.find((r) => r.error)?.error;
        if (error) failed(error);
      },
      onError: failed,
    },
    meetingAndIssues,
  );
  return {
    review: (items: ProposalReview[]) => m.mutate({ path: { workspace, id }, body: { items } }),
    pending: m.isPending,
  };
}

export function useUndo(workspace: string, id: string) {
  const failed = useFailed();
  const toast = useToast();
  const { t } = useTranslation();
  // Undoing a new issue deletes it, and it then has no link. One that still has it was changed since (task 060 §4).
  const undone = (proposals: ProposalResponse[]) => {
    for (const p of proposals) {
      if (p.operation === 'createIssue' && p.status === 'undone' && p.issue) toast.info(t('meeting.canceledInstead', { key: p.issue.key }));
    }
  };
  const one = useChange(
    {
      ...undoMeetingProposalMutation(),
      onSuccess: (proposal) => undone([proposal]),
      onError: failed,
    },
    meetingAndIssues,
  );
  const all = useChange(
    {
      ...undoMeetingMutation(),
      onSuccess: (results) => undone(results.map((r) => r.proposal)),
      onError: failed,
    },
    meetingAndIssues,
  );
  return {
    undo: (proposalId: string) => one.mutate({ path: { workspace, id, proposalId } }),
    undoAll: () => all.mutate({ path: { workspace, id } }),
  };
}

export function useUpdateMeetingSettings(workspace: string) {
  const m = useChange({ ...updateMeetingSettingsMutation(), onError: useFailed() }, () => [meeting]);
  return (body: Parameters<typeof m.mutate>[0]['body']) => m.mutate({ path: { workspace }, body });
}
