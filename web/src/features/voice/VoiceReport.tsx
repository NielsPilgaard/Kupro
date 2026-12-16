import { useEffect, useId, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { VoiceReportTrigger } from '../../api/gen/types.gen';
import { loadReportAudio, type Utterance } from '../../api/voiceReports';
import { Button } from '../../components/ui';

/** The privacy page's voice section on the public site (task 059 §2). */
const privacyUrl = (language: string) => (language === 'da' ? 'https://kupro.dk/da/privatliv#voice' : 'https://kupro.dk/privacy#voice');

/**
 * Task 059, prototype 01: a quiet link on the voice card that opens the question in place. Nothing is sent before Send;
 * Don't send folds the question back into the link, so the person can still change their mind while the card is open.
 */
export function ReportOffer({
  trigger,
  utterance,
  sheet,
  open: openAtFirst = false,
  onSend,
}: {
  trigger: VoiceReportTrigger;
  utterance: Utterance;
  sheet: boolean;
  /** Opened at once, as from the undo toast's "Tell us what went wrong". */
  open?: boolean;
  /** Resolves true once sent. */
  onSend(trigger: VoiceReportTrigger, utterance: Utterance, note: string): Promise<boolean>;
}) {
  const { t, i18n } = useTranslation();
  const [open, setOpen] = useState(openAtFirst);
  const [note, setNote] = useState('');
  const [sending, setSending] = useState(false);
  const heading = useRef<HTMLHeadingElement>(null);
  const link = useRef<HTMLButtonElement>(null);
  const moved = useRef(openAtFirst);
  const id = useId();
  const typed = !utterance.audio;

  // Focus follows the change: to the question when it opens, back to the link when it folds.
  useEffect(() => {
    if (!moved.current) return;
    if (open) heading.current?.focus();
    else link.current?.focus();
  }, [open]);
  const toggle = (next: boolean) => {
    moved.current = true;
    setOpen(next);
  };

  const label =
    trigger === 'wrongReading' ? t('voiceReport.notSaid') : trigger === 'undone' ? t('voiceReport.tell') : t(typed ? 'voiceReport.offerTyped' : 'voiceReport.offer');
  if (!open) {
    return (
      <div>
        <button
          ref={link}
          type="button"
          aria-expanded="false"
          data-testid="voice-report-offer"
          onClick={() => toggle(true)}
          className={`text-left text-sm text-mute underline underline-offset-3 hover:text-acc-ink ${sheet ? 'min-h-11' : ''}`}
        >
          {label}
        </button>
      </div>
    );
  }

  const fact = (key: 'get' | 'getTyped' | 'who' | 'whoTyped' | 'long') => (
    <p>
      <b>{t(`voiceReport.consent.${key}Lead`)}</b> {t(`voiceReport.consent.${key}`)}
    </p>
  );
  const big = sheet ? 'h-12! flex-1 justify-center' : 'flex-1 justify-center';
  return (
    <section aria-labelledby={id} className="flex flex-col gap-3 rounded-r2 bg-sunk p-3.5" data-testid="voice-report-consent">
      <h2 id={id} ref={heading} tabIndex={-1} className="text-lg font-semibold outline-none">
        {t(typed ? 'voiceReport.consent.questionTyped' : 'voiceReport.consent.question')}
      </h2>
      {utterance.audio && <Recording blob={utterance.audio} />}
      <div className="flex flex-col gap-1.5 text-sm">
        <p>{t('voiceReport.consent.why')}</p>
        {fact(typed ? 'getTyped' : 'get')}
        {fact(typed ? 'whoTyped' : 'who')}
        {fact('long')}
        <p>{t('voiceReport.consent.publish')}</p>
        {!typed && <p>{t('voiceReport.consent.others')}</p>}
      </div>
      <a href={privacyUrl(i18n.language)} target="_blank" rel="noreferrer" className="self-start text-sm text-acc-ink underline">
        {t('voiceReport.privacy')}
      </a>
      <label className="flex flex-col gap-1">
        <span className="text-sm font-semibold">
          {t('voiceReport.note')} <span className="font-normal text-mute">{t('voiceReport.optional')}</span>
        </span>
        <textarea
          rows={2}
          maxLength={500}
          value={note}
          onChange={(e) => setNote(e.target.value)}
          className="w-full resize-y rounded-r1 border border-line bg-panel px-2 py-1.5"
        />
      </label>
      {/* Equal weight: same look, same size, neither preselected (consent must be freely given). */}
      <div className="flex gap-2">
        <Button
          disabled={sending}
          className={`${big} border-acc! font-semibold text-acc-ink!`}
          onClick={() => {
            setSending(true);
            void onSend(trigger, utterance, note).finally(() => setSending(false));
          }}
        >
          {t('voiceReport.send')}
        </Button>
        <Button disabled={sending} className={`${big} border-acc! font-semibold text-acc-ink!`} onClick={() => toggle(false)}>
          {t('voiceReport.dontSend')}
        </Button>
      </div>
    </section>
  );
}

/** Plays a recording from memory: the browser's own player, so it works with the keyboard and screen readers. */
export function Recording({ blob, autoPlay }: { blob: Blob; autoPlay?: boolean }) {
  const { t } = useTranslation();
  const player = useRef<HTMLAudioElement>(null);
  // The object URL lives as long as the player shows this recording, so nothing of it outlives the card (D2).
  useEffect(() => {
    const url = URL.createObjectURL(blob);
    if (player.current) player.current.src = url;
    return () => URL.revokeObjectURL(url);
  }, [blob]);
  // One spoken command: its transcript is shown beside it, so the player needs no captions.
  return <audio ref={player} controls autoPlay={autoPlay} aria-label={t('voiceReport.play')} className="w-full" />;
}

/**
 * A stored report's recording, fetched only when asked: for an operator every fetch is a logged listen, so opening a
 * report doesn't count as one.
 */
export function StoredRecording({ id, operator, seconds }: { id: string; operator: boolean; seconds: number }) {
  const { t, i18n } = useTranslation();
  const [blob, setBlob] = useState<Blob | null>(null);
  const [state, setState] = useState<'idle' | 'loading' | 'failed'>('idle');
  if (blob) return <Recording blob={blob} autoPlay />;
  return (
    <div className="flex flex-wrap items-center gap-2">
      <Button
        disabled={state === 'loading'}
        data-testid="voice-report-listen"
        onClick={() => {
          setState('loading');
          loadReportAudio(id, operator).then(setBlob, () => setState('failed'));
        }}
      >
        {t('voiceReport.listen', { seconds: seconds.toLocaleString(i18n.language, { maximumFractionDigits: 1 }) })}
      </Button>
      {state === 'failed' && (
        <span role="alert" className="text-sm text-bad">
          {t('voiceReport.listenFailed')}
        </span>
      )}
    </div>
  );
}
