import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useAskForHours } from '../../api/meetings';
import type { MeetingUsageResponse } from '../../api/gen/types.gen';
import { useToast } from '../../components/Toasts';
import { Button } from '../../components/ui';
import { useDate } from '../../lib/format';

type Place = 'meeting' | 'voice' | 'settings';

/**
 * "Ask Kupro for more hours" (task 043, prototype 01 One click), where the hours run low: the meeting panel, the voice
 * card and Settings → AI. In Kupro's private beta only; the server says when asking is open (`canRequest`: an Owner or
 * Member, from 80 % used, nothing pending or declined). One click sends it; a note can follow in the same place.
 */
export function HoursAsk({ workspace, usage, place }: { workspace: string; usage: MeetingUsageResponse | null | undefined; place: Place }) {
  const { t } = useTranslation();
  const date = useDate();
  const toast = useToast();
  const ask = useAskForHours(workspace);
  const [justAsked, setJustAsked] = useState(false);
  const [note, setNote] = useState('');
  const request = usage?.request;
  if (!usage) return null;

  const failed = (error: unknown) => toast.error((error as { detail?: string } | null)?.detail ?? t('ai.hours.failed'));
  // The note after the one click: on an open request, and on the first request's grant, which comes at once.
  const noteForm = (youAsked: boolean) => (
    <form
      className="flex flex-col gap-2"
      onSubmit={(e) => {
        e.preventDefault();
        const text = note.trim();
        if (!text) return;
        void ask.ask(text).then(() => {
          setNote('');
          setJustAsked(false);
          toast.info(t('ai.hours.noteAdded'));
        }, failed);
      }}
    >
      <label className="flex flex-col gap-1">
        <span className="text-xs text-mute">{t(youAsked ? 'ai.hours.noteLabel' : 'ai.hours.joinLabel')}</span>
        <textarea
          rows={2}
          maxLength={500}
          value={note}
          onChange={(e) => setNote(e.target.value)}
          placeholder={t('ai.hours.notePlaceholder')}
          className="min-w-0 rounded-r1 border border-line bg-panel p-2"
        />
      </label>
      <Button type="submit" className="self-start" disabled={ask.isPending || !note.trim()}>
        {t(youAsked ? 'ai.hours.addNote' : 'ai.hours.join')}
      </Button>
    </form>
  );
  const box = 'flex flex-col gap-2 rounded-r2 border p-3 text-sm';

  if (usage.canRequest) {
    return (
      <div className={`${box} ${usage.spent ? 'border-warn' : 'border-line'}`} data-testid="hours-ask">
        <div className="flex flex-wrap items-center gap-2">
          <Button
            variant="primary"
            disabled={ask.isPending}
            onClick={() =>
              void ask.ask().then(
                (state) => {
                  setJustAsked(true);
                  toast.info(state.status === 'granted' ? t('ai.hours.grantedNow', { count: state.hoursGranted }) : t('ai.hours.sent'));
                },
                failed,
              )
            }
          >
            {t('ai.hours.ask')}
          </Button>
          <span className="text-xs text-mute">{t('ai.hours.askHint')}</span>
        </div>
      </div>
    );
  }

  if (request?.status === 'open') {
    const showNote = justAsked || place === 'settings';
    return (
      <div className={`${box} border-line`} data-testid="hours-asked">
        <span>
          <b data-sensitive>{t('ai.hours.asked', { date: date(request.askedAt), name: request.askedBy })}</b> {t('ai.hours.replyByEmail')}
        </span>
        {showNote && noteForm(request.youAsked)}
      </div>
    );
  }

  if (request?.status === 'granted' && (justAsked || (place !== 'voice' && (usage.hoursGranted ?? 0) > 0))) {
    return (
      <div className={`${box} border-ok`} data-testid="hours-granted">
        <span>
          {t('ai.hours.granted', { count: request.hoursGranted, date: date(usage.resetsOn) })}
          {request.reply ? ` “${request.reply}”` : ''}
        </span>
        {justAsked && request.youAsked && noteForm(true)}
      </div>
    );
  }

  if (request?.status === 'declined') {
    return (
      <p className={`${box} border-line`} data-testid="hours-declined">
        {t('ai.hours.declined', { reply: request.reply ?? '' })}
      </p>
    );
  }

  return null;
}
