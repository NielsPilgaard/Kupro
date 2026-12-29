import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useNavigate, useParams, useRouter, useSearch } from '@tanstack/react-router';
import { Mic } from 'lucide-react';
import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { getMeOptions, getMeQueryKey, getWorkspaceOptions, updateMeMutation } from '../../api/gen/@tanstack/react-query.gen';
import type { MeResponse, VoiceInterpretation, VoiceReportTrigger, VoiceTarget } from '../../api/gen/types.gen';
import { applyChange } from '../../api/changes';
import { applyOperation, interpretAudio, interpretText, transcribe, VoiceError, type VoiceScreen } from '../../api/voice';
import { sendVoiceReport, type Utterance } from '../../api/voiceReports';
import { useToast } from '../../components/Toasts';
import { useUi } from '../../app/UiContext';
import { recordUtterance, type Recording } from '../../lib/microphone';
import { VoiceCard, type CardState, type Selection } from './VoiceCard';
import { appliesAtOnce, blockedKeys, dictationField, insertAtCursor, replaceRange, routeFor, type DictationField } from './voice';

type Phase = 'idle' | 'listening' | 'thinking';

interface VoiceApi {
  style: 'topBar' | 'thumb';
  phase: Phase;
  /** Start listening (button down, hotkey down). */
  press(): void;
  /** Stop and send (button up, hotkey up). */
  release(): void;
}

const VoiceContext = createContext<VoiceApi | null>(null);

/** Null outside a workspace, where there is no voice control. */
// eslint-disable-next-line react-refresh/only-export-components
export const useVoice = () => useContext(VoiceContext);

/** A short tap latches the microphone open until the next tap, for people who can't hold a button. */
const TAP_MS = 300;

/** After a change applies, its command can still be reported from the undo toast (task 059): as long as toasts with an action stay up, and a little longer. */
const KEEP_AFTER_APPLY_MS = 9000;

/**
 * Voice control everywhere in a workspace (task 036): push to talk with the person's button style or by holding
 * Ctrl+Space. A focused text field gets dictation; otherwise the utterance is read into changes (shown on a card, applied
 * through the issue endpoints with undo), a place (opened at once), or nothing. No always-on listening.
 */
export function VoiceProvider({ workspace, children }: { workspace: string; children: ReactNode }) {
  const { t, i18n } = useTranslation();
  const qc = useQueryClient();
  const toast = useToast();
  const ui = useUi();
  const navigate = useNavigate();
  const router = useRouter();
  const { project } = useParams({ strict: false }) as { project?: string };
  const { issue } = useSearch({ strict: false }) as { issue?: string };
  const { data: me } = useQuery(getMeOptions());
  const style = me?.voiceButton ?? 'topBar';
  // Task 059: only where the server takes reports and the workspace allows them, and only for its people, never guests.
  const { data: info } = useQuery(getWorkspaceOptions({ path: { workspace } }));
  const reportsAllowed = info?.voiceReports === 'allowed' && info.role !== 'guest';
  const { mutate: saveMe, mutateAsync: saveMeAsync } = useMutation({ ...updateMeMutation(), onSuccess: (profile) => qc.setQueryData(getMeQueryKey(), profile) });

  const [phase, setPhaseState] = useState<Phase>('idle');
  const [card, setCard] = useState<CardState | null>(null);
  const [busy, setBusy] = useState(false);
  const [announce, setAnnounce] = useState('');
  const recording = useRef<Promise<Recording | null> | null>(null);
  // The recording's time limit sends what was said, as letting go would.
  const releaseRef = useRef<() => void>(() => {});
  const field = useRef<DictationField | null>(null);
  const dictated = useRef<{ field: DictationField; range: { start: number; end: number }; said: string; tidied: string } | null>(null);
  // Read synchronously by press and release, which can come faster than a render.
  const phaseRef = useRef<Phase>('idle');
  // The last applied command, kept in memory only while its undo toast can still offer a report (task 059 D2).
  const applied = useRef<Utterance | null>(null);
  const appliedTimer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);
  const keepApplied = useCallback((utterance: Utterance | null) => {
    clearTimeout(appliedTimer.current);
    applied.current = utterance;
    if (utterance) appliedTimer.current = setTimeout(() => (applied.current = null), KEEP_AFTER_APPLY_MS);
  }, []);
  useEffect(() => () => clearTimeout(appliedTimer.current), []);
  const setPhase = useCallback((next: Phase) => {
    phaseRef.current = next;
    setPhaseState(next);
  }, []);
  // A command belongs to the workspace it was said in: another workspace drops its card and the recording kept for it.
  const [cardWorkspace, setCardWorkspace] = useState(workspace);
  if (cardWorkspace !== workspace) {
    setCardWorkspace(workspace);
    setCard(null);
  }
  // Where the person is now: a reading that comes back after a switch is for a workspace they left.
  const here = useRef(workspace);
  useEffect(() => {
    here.current = workspace;
    keepApplied(null);
    // A recording still going is dropped too, not read or reported in this workspace. One already let go keeps its own.
    const pending = recording.current;
    if (!pending || phaseRef.current !== 'listening') return;
    recording.current = null;
    void pending.then((rec) => rec?.cancel());
    setPhase('idle');
  }, [workspace, keepApplied, setPhase]);

  const language = i18n.language === 'da' ? 'da' : 'en';
  const screen = useMemo<VoiceScreen>(() => ({ issue, project, language }), [issue, project, language]);

  const close = useCallback(() => {
    setCard(null);
    field.current?.focus();
  }, []);

  const failed = useCallback((error: unknown, utterance?: Utterance) => {
    const code = error instanceof VoiceError ? error.code : 'failed';
    const key = blockedKeys[code];
    setCard({ kind: 'blocked', code: key ? code : 'failed', utterance: reportsAllowed ? utterance : undefined });
    // Says why, as the card does: "try again" would be wrong when the server has no speech model or the budget is spent.
    setAnnounce(t(key ? `voice.blocked.${key}Title` : 'voice.blocked.failed'));
  }, [t, reportsAllowed]);

  const placeName = useCallback(
    (target: VoiceTarget) => {
      const place =
        target.view === 'issue' ? target.issue! : t(`voice.place.${target.view}`, { project: target.project ?? '' });
      return target.assignee ? t('voice.place.for', { place, name: target.assignee.name }) : place;
    },
    [t],
  );

  const apply = useCallback(
    async (selections: Selection[], auto = false, utterance?: Utterance) => {
      setBusy(true);
      const undos: (() => Promise<void>)[] = [];
      try {
        await applyChange(qc, workspace, [{ kind: 'issue' }], async () => {
          for (const s of selections) undos.push(await applyOperation(workspace, s.op, s.key));
        });
      } catch (error) {
        toast.error(t('voice.applyFailed', { detail: error instanceof VoiceError ? error.message : '' }));
      } finally {
        setBusy(false);
      }
      if (undos.length === 0) return;
      setCard(null);
      // Undone, the command may be worth telling Kupro about: the undone toast offers this one, while it is still kept.
      // Kept only where a report can be offered (D2).
      const kept = reportsAllowed ? (utterance ?? null) : null;
      keepApplied(kept);
      const tell = () => {
        if (!kept || applied.current !== kept) return;
        keepApplied(null);
        setCard({ kind: 'report', utterance: kept });
      };
      const keys = [...new Set(selections.slice(0, undos.length).map((s) => s.key ?? (s.op.operation === 'createSprint' ? s.op.value : t('voice.newIssue'))))].join(', ');
      const message = t('voice.applied', { count: undos.length, keys });
      setAnnounce(message);
      const undoAll = {
        label: t('voice.undo'),
        run: () =>
          void (async () => {
            try {
              await applyChange(qc, workspace, [{ kind: 'issue' }], async () => {
                for (const undo of undos.reverse()) await undo();
              });
              if (kept && applied.current === kept) {
                keepApplied(kept);
                toast.info(t('voice.undone'), { label: t('voiceReport.tell'), run: tell });
              } else toast.info(t('voice.undone'));
            } catch {
              toast.error(t('voice.undoFailed'));
            }
          })(),
      };
      // Applied without asking: the toast offers to stop that, so auto mode is as easy to leave as to enter.
      // Pressing it closes the toast, so a failed save brings its own retry.
      const stopAutoApply = () =>
        void saveMeAsync({ body: { voiceAutoApply: false } }).then(
          () => toast.info(t('voice.askingFirst')),
          () => toast.error(t('voice.askFirstFailed'), { label: t('common.retry'), run: stopAutoApply }),
        );
      toast.info(message, auto ? [undoAll, { label: t('voice.askFirst'), run: stopAutoApply }] : undoAll);
    },
    [workspace, qc, toast, t, saveMeAsync, keepApplied, reportsAllowed],
  );

  const handle = useCallback(
    (reading: VoiceInterpretation, utterance: Utterance) => {
      // Read after a switch: the card stays, for its report (task 059), but its suggestion and examples name the old
      // workspace's issues, and a tap would read them in this one (task 048 §5).
      if (utterance.workspace !== here.current) reading = { ...reading, suggestion: null, examples: [] };
      if (reading.kind === 'navigate' && reading.navigate?.view === 'newIssue') {
        setCard(null);
        ui.setCreateOpen(true, reading.navigate.project ?? '');
        setAnnounce(t('voice.opened', { place: placeName(reading.navigate) }));
        return;
      }
      if (reading.kind === 'navigate' && reading.navigate) {
        setCard(null);
        void navigate(routeFor(workspace, reading.navigate) as Parameters<typeof navigate>[0]);
        const message = t('voice.opened', { place: placeName(reading.navigate) });
        setAnnounce(message);
        toast.info(message);
        return;
      }
      // Read now, not from the render that sent the command: "Ask first" may have been pressed while it was being read.
      const autoApply = qc.getQueryData<MeResponse>(getMeQueryKey())?.voiceAutoApply ?? false;
      if (appliesAtOnce(reading, autoApply)) {
        void apply(
          reading.operations.map((op) => ({ op })),
          true,
          utterance,
        );
        return;
      }
      setCard({ kind: 'reading', reading, utterance: reportsAllowed ? utterance : undefined });
      setAnnounce(reading.kind === 'none' ? t(`voice.none.${reading.reason ?? 'notUnderstood'}`) : reading.text);
    },
    [workspace, navigate, placeName, toast, t, apply, qc, ui, reportsAllowed],
  );

  const press = useCallback(() => {
    if (phaseRef.current !== 'idle') return;
    field.current = dictationField(document.activeElement);
    // A new command: the last one can no longer be reported (D2).
    keepApplied(null);
    setPhase('listening');
    setCard(style === 'topBar' || field.current ? { kind: 'listening', dictating: !!field.current } : null);
    setAnnounce(t(field.current ? 'voice.status.dictating' : 'voice.status.listening'));
    recording.current = recordUtterance(() => releaseRef.current()).catch((e: unknown) => {
      // Allowed but no device is a different fix from a refused permission.
      const key = e instanceof DOMException && (e.name === 'NotFoundError' || e.name === 'OverconstrainedError') ? 'noMicrophone' : 'microphone';
      setPhase('idle');
      setCard({ kind: 'blocked', code: key });
      setAnnounce(t(`voice.blocked.${key}Title`));
      return null;
    });
  }, [style, t, setPhase, keepApplied]);

  const release = useCallback(() => {
    if (phaseRef.current !== 'listening' || !recording.current) return;
    const pending = recording.current;
    recording.current = null;
    setPhase('thinking');
    setAnnounce(t('voice.status.thinking'));
    setCard((c) => (c ? { kind: 'thinking' } : c));
    void (async () => {
      const rec = await pending;
      if (!rec) {
        setPhase('idle');
        return;
      }
      const wav = await rec.stop();
      try {
        if (!wav) {
          setCard({ kind: 'reading', reading: { kind: 'none', text: '', operations: [], navigate: null, reason: 'nothingHeard', extractor: 'keyword', budgetSpent: false, suggestion: null, examples: [] } });
          return;
        }
        const target = field.current;
        if (target) {
          const heard = await transcribe(workspace, language, wav);
          if (!heard.text) {
            setCard(null);
            return;
          }
          target.focus();
          const range = insertAtCursor(target, heard.text);
          setAnnounce(t('voice.dictated'));
          if (heard.tidied) {
            dictated.current = { field: target, range, said: heard.text, tidied: heard.tidied };
            setCard({ kind: 'tidy', said: heard.text, tidied: heard.tidied });
          } else setCard(null);
          return;
        }
        const started = Date.now();
        try {
          const reading = await interpretAudio(workspace, screen, wav);
          handle(reading, { audio: wav, text: reading.text, reading, latencyMs: Date.now() - started, workspace });
        } catch (error) {
          failed(error, { audio: wav, text: '', reading: null, latencyMs: Date.now() - started, workspace });
        }
      } catch (error) {
        failed(error);
      } finally {
        setPhase('idle');
      }
    })();
  }, [workspace, language, screen, handle, failed, t, setPhase]);

  useEffect(() => {
    releaseRef.current = release;
  }, [release]);

  const type = useCallback(
    (text: string) => {
      setPhase('thinking');
      setCard({ kind: 'thinking' });
      keepApplied(null);
      const started = Date.now();
      interpretText(workspace, screen, text)
        .then((reading) => handle(reading, { audio: null, text, reading, latencyMs: Date.now() - started, workspace }), (error: unknown) => failed(error))
        .finally(() => setPhase('idle'));
    },
    [workspace, screen, handle, failed, setPhase, keepApplied],
  );

  const report = useCallback(
    async (trigger: VoiceReportTrigger, utterance: Utterance, note: string) => {
      try {
        // The page as its route pattern, never its ids (task 047's rule).
        const route = router.state.matches.at(-1)?.fullPath ?? null;
        await sendVoiceReport(trigger, utterance, note, { language, route, button: style });
      } catch (error) {
        const code = error instanceof VoiceError ? error.code : '';
        toast.error(t(code === 'voice_report_limit' ? 'voiceReport.limit' : code === 'voice_reports_off' ? 'voiceReport.off' : 'voiceReport.failed'));
        return false;
      }
      setCard(null);
      toast.info(t('voiceReport.sent'), {
        label: t('voiceReport.see'),
        run: () => void navigate({ to: '/w/$workspace/settings/voice', params: { workspace } }),
      });
      return true;
    },
    [workspace, language, style, router, toast, t, navigate],
  );

  const tidy = useCallback(
    (accept: boolean) => {
      const d = dictated.current;
      dictated.current = null;
      setCard(null);
      if (!d) return;
      d.field.focus();
      if (accept && !replaceRange(d.field, d.range, d.said, d.tidied)) toast.info(t('voice.tidy.gone'));
    },
    [toast, t],
  );

  // Hold Ctrl+Space to talk, with either button style. Works in text fields too: that is dictation. Held lives outside
  // the effect: data loading mid-hold gives release a new identity and re-registers the listeners, and the key-up must
  // still find it.
  const held = useRef(false);
  useEffect(() => {
    const down = (e: KeyboardEvent) => {
      if (e.code !== 'Space' || !e.ctrlKey || e.repeat) return;
      e.preventDefault();
      held.current = true;
      press();
    };
    const up = (e: KeyboardEvent) => {
      if (!held.current || (e.code !== 'Space' && e.key !== 'Control')) return;
      held.current = false;
      release();
    };
    window.addEventListener('keydown', down);
    window.addEventListener('keyup', up);
    return () => {
      window.removeEventListener('keydown', down);
      window.removeEventListener('keyup', up);
    };
  }, [press, release]);

  // The thumb button sits where toasts would; they move up above it.
  useEffect(() => {
    if (style !== 'thumb') return;
    document.documentElement.style.setProperty('--voice-clear', '5.5rem');
    return () => {
      document.documentElement.style.removeProperty('--voice-clear');
    };
  }, [style]);

  const api = useMemo<VoiceApi>(() => ({ style, phase, press, release }), [style, phase, press, release]);

  return (
    <VoiceContext.Provider value={api}>
      {children}
      {style === 'thumb' && <ThumbButton />}
      {card && (
        <VoiceCard
          state={card}
          variant={style === 'thumb' ? 'sheet' : 'card'}
          busy={busy}
          onApply={(s) => void apply(s, false, card.kind === 'reading' ? card.utterance : undefined)}
          onType={type}
          onTidy={tidy}
          onClose={close}
          onReport={reportsAllowed ? report : undefined}
          workspace={workspace}
          autoApply={me?.voiceAutoApply ?? false}
          onAutoApply={
            me
              ? (on) =>
                  saveMe(
                    { body: { voiceAutoApply: on } },
                    { onError: () => toast.error(t(on ? 'voice.autoApplyFailed' : 'voice.askFirstFailed')) },
                  )
              : undefined
          }
        />
      )}
      <div className="sr-only" aria-live="polite" role="status">
        {announce}
      </div>
    </VoiceContext.Provider>
  );
}

/**
 * Hold to talk. A short tap or the keyboard (Enter, Space) latches it open until the next press. The pointer goes down
 * without taking focus, so a focused text field still gets the dictation.
 */
function usePushToTalk(voice: VoiceApi) {
  const downAt = useRef(0);
  const latched = useRef(false);
  return {
    onPointerDown: (e: React.PointerEvent<HTMLButtonElement>) => {
      e.preventDefault();
      e.currentTarget.setPointerCapture?.(e.pointerId);
      if (latched.current) {
        latched.current = false;
        voice.release();
        return;
      }
      downAt.current = Date.now();
      voice.press();
    },
    onPointerUp: () => {
      if (latched.current || downAt.current === 0) return;
      if (Date.now() - downAt.current < TAP_MS) latched.current = true;
      else voice.release();
      downAt.current = 0;
    },
    onPointerCancel: () => {
      downAt.current = 0;
      latched.current = false;
      voice.release();
    },
    onClick: (e: React.MouseEvent<HTMLButtonElement>) => {
      // Keyboard activation (detail 0) toggles; pointer clicks are handled above.
      if (e.detail !== 0) return;
      if (voice.phase === 'listening') voice.release();
      else voice.press();
    },
    'aria-pressed': voice.phase === 'listening',
  };
}

function useLabel(phase: Phase) {
  const { t } = useTranslation();
  return t(phase === 'listening' ? 'voice.button.listening' : phase === 'thinking' ? 'voice.button.thinking' : 'voice.button.idle');
}

/** Prototype 01: a microphone button in the top bar, next to search. Renders nothing for the thumb style or outside a workspace. */
export function TopBarMic() {
  const voice = useVoice();
  const handlers = usePushToTalk(voice ?? { style: 'topBar', phase: 'idle', press: () => {}, release: () => {} });
  const label = useLabel(voice?.phase ?? 'idle');
  if (!voice || voice.style !== 'topBar') return null;
  const live = voice.phase === 'listening';
  return (
    <button
      type="button"
      data-voice-ui=""
      {...handlers}
      aria-label={label}
      title={label}
      className={`inline-flex h-[var(--control)] touch-none items-center gap-2 rounded-full border px-2.5 select-none ${!live ? '2xl:pr-1.5' : ''} ${
        live ? 'border-acc bg-acc text-on-acc' : 'border-line bg-panel text-ink hover:border-acc'
      }`}
    >
      {voice.phase === 'thinking' ? (
        <span className="size-3.5 animate-spin rounded-full border-2 border-line border-t-acc" aria-hidden="true" />
      ) : (
        <Mic size={16} strokeWidth={1.5} aria-hidden="true" />
      )}
      {!live && (
        // Only on wide screens: at the 1.25× scale (task 046) the hint crowds the top bar beside an open issue panel.
        <span className="max-2xl:hidden">
          <kbd>Ctrl Space</kbd>
        </span>
      )}
    </button>
  );
}

/** Prototype 03: a large round button within thumb reach, on every screen of the workspace. */
function ThumbButton() {
  const voice = useVoice()!;
  const handlers = usePushToTalk(voice);
  const label = useLabel(voice.phase);
  const live = voice.phase === 'listening';
  return (
    <button
      type="button"
      data-voice-ui=""
      {...handlers}
      aria-label={label}
      title={label}
      // Listening, it sits above the dictation sheet (z-40), so the tap that stops a latched microphone reaches it.
      className={`fixed right-4 bottom-[max(calc(var(--tabbar)+var(--bar-clear)),env(safe-area-inset-bottom))] grid size-16 touch-none place-items-center rounded-full shadow-float select-none ${
        live ? 'z-50 scale-110 bg-acc text-on-acc ring-4 ring-sel' : 'z-30 bg-acc text-on-acc hover:brightness-110'
      } transition-transform duration-[var(--dur-1)]`}
    >
      {voice.phase === 'thinking' ? (
        <span className="size-6 animate-spin rounded-full border-2 border-on-acc border-t-transparent" aria-hidden="true" />
      ) : (
        <Mic size={28} strokeWidth={1.75} aria-hidden="true" />
      )}
    </button>
  );
}
