import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import type { IssueState, VoiceInterpretation, VoiceOperation, VoiceReportTrigger } from '../../api/gen/types.gen';
import { useMeetingSettings } from '../../api/meetings';
import { Button } from '../../components/ui';
import { useDate } from '../../lib/format';
import { HoursAsk } from '../ai/HoursAsk';
import type { Utterance } from '../../api/voiceReports';
import { blockedKeys, tidyDiff } from './voice';
import { ReportOffer } from './VoiceReport';

/** What the card shows: one utterance's way through listening, thinking and its result (task 036). */
export type CardState =
  | { kind: 'listening'; dictating: boolean }
  | { kind: 'thinking' }
  | { kind: 'reading'; reading: VoiceInterpretation; utterance?: Utterance }
  | { kind: 'blocked'; code: string; utterance?: Utterance }
  /** "Tell us what went wrong" from the undo toast (task 059): the undone command, with the question open. */
  | { kind: 'report'; utterance: Utterance }
  | { kind: 'tidy'; said: string; tidied: string };

/** One change to apply; `key` is the issue picked for a proposal with candidates. */
export interface Selection {
  op: VoiceOperation;
  key?: string;
}

interface Props {
  state: CardState;
  /** `card` drops down under the top bar (prototype 01); `sheet` is the thumb button's bottom sheet (prototype 03). */
  variant: 'card' | 'sheet';
  busy?: boolean;
  onApply(selections: Selection[]): void;
  onType(text: string): void;
  onTidy(accept: boolean): void;
  onClose(): void;
  /** In a workspace: when the AI hours are used up, the card offers to ask Kupro for more (task 043). */
  workspace?: string;
  /** "Apply sure changes without asking": the card offers to turn it on, so auto mode is one tick away. */
  autoApply?: boolean;
  onAutoApply?(on: boolean): void;
  /** Set when the person may send a failed command to Kupro (task 059); resolves true once sent. */
  onReport?(trigger: VoiceReportTrigger, utterance: Utterance, note: string): Promise<boolean>;
}

/** What went wrong on a card that can offer a report, or null when it offers none. */
// eslint-disable-next-line react-refresh/only-export-components
export function reportTrigger(state: CardState): VoiceReportTrigger | null {
  if (!('utterance' in state) || !state.utterance) return null;
  if (state.kind === 'report') return 'undone';
  if (state.kind === 'blocked') return state.code === 'failed' ? 'slowOrFailed' : null;
  if (state.kind !== 'reading') return null;
  const { reading } = state;
  if (reading.kind === 'operations') return 'wrongReading';
  if (reading.kind !== 'none') return null;
  if (reading.reason === 'notUnderstood' || reading.reason === 'notFound') return 'notUnderstood';
  // Nothing heard in a recording worth keeping; a press too short to record has no recording, so no offer.
  return reading.reason === 'nothingHeard' && state.utterance.audio ? 'nothingHeard' : null;
}

/** The confirmation card or bottom sheet: the diff, why a change waits, Enter applies, Escape closes. */
export function VoiceCard({ state, variant, busy, onApply, onType, onTidy, onClose, workspace, autoApply, onAutoApply, onReport }: Props) {
  const { t } = useTranslation();
  const sheet = variant === 'sheet';
  const frame = sheet
    ? 'fixed inset-x-0 bottom-0 z-40 max-h-[80vh] overflow-auto rounded-t-[var(--r2)] border-t border-line bg-panel p-4 pb-6 text-lg shadow-float'
    : 'fixed top-[calc(var(--topbar)+8px)] left-1/2 z-40 max-h-[calc(100vh-var(--topbar)-24px)] w-[min(560px,calc(100vw-24px))] -translate-x-1/2 overflow-auto rounded-r2 border border-line bg-panel p-4 shadow-float';

  const trigger = onReport ? reportTrigger(state) : null;
  const offer =
    trigger && 'utterance' in state && state.utterance ? (
      <ReportOffer trigger={trigger} utterance={state.utterance} sheet={sheet} open={state.kind === 'report'} onSend={onReport!} />
    ) : null;

  return (
    <div
      role="dialog"
      aria-label={t('voice.talk')}
      data-voice-ui=""
      data-sensitive
      className={frame}
      onKeyDown={(e) => {
        if (e.key === 'Escape') {
          e.stopPropagation();
          onClose();
        }
      }}
    >
      {state.kind === 'listening' && <Status text={t(state.dictating ? 'voice.status.dictating' : 'voice.status.listening')} live />}
      {state.kind === 'thinking' && <Status text={t('voice.status.thinking')} />}
      {state.kind === 'reading' && (
        <Reading
          reading={state.reading}
          sheet={sheet}
          busy={busy}
          onApply={onApply}
          onType={onType}
          onClose={onClose}
          autoApply={autoApply}
          onAutoApply={onAutoApply}
          offer={offer}
        />
      )}
      {state.kind === 'report' && (
        <div className="flex flex-col gap-3">
          {state.utterance.text && (
            <p className="text-mute italic">
              <span className="not-italic">{t('voice.said')}:</span> “{state.utterance.text}”
            </p>
          )}
          {offer}
          <Footer sheet={sheet} onClose={onClose} />
        </div>
      )}
      {state.kind === 'blocked' && (
        <>
          {state.code === 'ai_budget_spent' && workspace ? <BudgetSpent workspace={workspace} /> : <Blocked code={state.code} />}
          {offer && <div className="mt-3">{offer}</div>}
          <TypeInstead sheet={sheet} onType={onType} focus />
          <Footer sheet={sheet} onClose={onClose} />
        </>
      )}
      {state.kind === 'tidy' && <Tidy said={state.said} tidied={state.tidied} sheet={sheet} onTidy={onTidy} />}
    </div>
  );
}

function Status({ text, live }: { text: string; live?: boolean }) {
  return (
    <div className="flex items-center gap-3">
      {live ? (
        <span className="inline-flex h-5 items-center gap-[3px]" aria-hidden="true">
          {[0, 1, 2, 3, 4].map((i) => (
            <i key={i} className="h-2.5 w-[3px] animate-pulse rounded-full bg-acc" style={{ animationDelay: `${i * 100}ms` }} />
          ))}
        </span>
      ) : (
        <span className="size-3.5 animate-spin rounded-full border-2 border-line border-t-acc" aria-hidden="true" />
      )}
      <span className="font-semibold">{text}</span>
    </div>
  );
}

function Reading({
  reading,
  sheet,
  busy,
  onApply,
  onType,
  onClose,
  autoApply,
  onAutoApply,
  offer,
}: {
  reading: VoiceInterpretation;
  sheet: boolean;
  busy?: boolean;
  onApply(selections: Selection[]): void;
  onType(text: string): void;
  onClose(): void;
  autoApply?: boolean;
  onAutoApply?(on: boolean): void;
  /** Task 059's offer to send this command to Kupro: under the message, or under the changes. */
  offer?: ReactNode;
}) {
  const { t } = useTranslation();
  const ops = reading.operations;
  const [checked, setChecked] = useState(() => ops.map((op) => !op.needsIssue));
  const [picked, setPicked] = useState<(string | undefined)[]>(() => ops.map(() => undefined));
  const apply = useRef<HTMLButtonElement>(null);
  // A new title is free text, so one misheard word can be put right before it applies.
  const [titles, setTitles] = useState(() => ops.map((op) => op.value));
  const selections = ops
    .map((op, i) => ({ op: withTitle(op, titles[i] ?? ''), key: picked[i] ?? op.issue?.key, on: checked[i] }))
    // A title edited back to the old one changes nothing.
    .filter((s) => s.on && s.op.value && !(s.op.operation === 'title' && s.op.value === s.op.before) && (s.key || isCreate(s.op)))
    .map(({ op, key }) => ({ op, key }));

  // Enter applies: the Apply button has focus as soon as the card shows.
  useEffect(() => apply.current?.focus(), []);

  return (
    <div className="flex flex-col gap-3">
      {reading.text && (
        <p className="text-mute italic">
          <span className="not-italic">{t('voice.said')}:</span> “{reading.text}”
        </p>
      )}
      {reading.kind === 'none' && <p>{t(`voice.none.${reading.reason ?? 'notUnderstood'}`)}</p>}
      {reading.kind === 'none' && <NearMiss reading={reading} sheet={sheet} onType={onType} />}
      {ops.length > 0 && (
        <ul className="flex flex-col">
          {ops.map((op, i) => (
            <li key={i} className="flex items-start gap-3 border-t border-line py-2 first:border-t-0">
              <input
                type="checkbox"
                className={`mt-1 ${sheet ? 'size-5' : ''}`}
                checked={checked[i]}
                disabled={op.needsIssue && !picked[i]}
                onChange={(e) => setChecked((c) => c.map((v, j) => (j === i ? e.target.checked : v)))}
                aria-label={`${t(`meeting.op.${op.operation}`)} ${op.issue?.key ?? picked[i] ?? ''}`}
              />
              <div className="flex min-w-0 flex-1 flex-col gap-1">
                <span className="truncate">
                  {isCreate(op) ? (
                    <span className="font-semibold">{t(op.operation === 'createSprint' ? 'voice.newSprint' : 'voice.newIssue')}</span>
                  ) : (
                    op.issue && (
                      <>
                        <span className="font-mono text-mute">{op.issue.key}</span> {op.operation !== 'title' && op.issue.title}
                      </>
                    )
                  )}
                </span>
                {op.operation === 'title' ? (
                  <>
                    {op.before && <span className="text-mute line-through">{op.before}</span>}
                    {/* Wraps, so the whole title can be checked on a phone. */}
                    <textarea
                      aria-label={t('voice.newTitle')}
                      rows={2}
                      maxLength={500}
                      value={titles[i]}
                      onChange={(e) => setTitles((v) => v.map((x, j) => (j === i ? e.target.value : x)))}
                      onKeyDown={(e) => {
                        // Enter that confirms an IME composition (keyCode 229 in older browsers) is no approval.
                        if (e.key !== 'Enter' || e.nativeEvent.isComposing || e.keyCode === 229) return;
                        e.preventDefault();
                        if (!busy && selections.length > 0) onApply(selections);
                      }}
                      className={`w-full resize-none rounded-r1 border border-line bg-panel px-2 font-semibold [field-sizing:content] ${sheet ? 'py-2.5' : 'py-1.5'}`}
                    />
                  </>
                ) : (
                  <Diff op={op} />
                )}
                {op.held.filter((h) => h !== 'ambiguous').map((h) => (
                  <span key={h} className="text-sm text-warn">
                    {t(`voice.held.${h}`)}
                  </span>
                ))}
                {op.needsIssue && op.candidates.length > 0 && (
                  <fieldset className="flex flex-col gap-1">
                    <legend className="text-sm text-warn">{t('voice.pick')}</legend>
                    {op.candidates.map((c) => (
                      <label key={c.key} className={`flex items-center gap-2 ${sheet ? 'min-h-11' : ''}`}>
                        <input
                          type="radio"
                          name={`pick-${i}`}
                          checked={picked[i] === c.key}
                          onChange={() => {
                            setPicked((p) => p.map((v, j) => (j === i ? c.key : v)));
                            setChecked((x) => x.map((v, j) => (j === i ? true : v)));
                          }}
                        />
                        <span className="font-mono text-mute">{c.key}</span>
                        <span className="truncate">{c.title}</span>
                      </label>
                    ))}
                  </fieldset>
                )}
              </div>
            </li>
          ))}
        </ul>
      )}
      {reading.budgetSpent && <p className="text-sm text-mute">{t(reading.dailyLimit ? 'voice.keywordToday' : 'voice.keyword')}</p>}
      {ops.length > 0 && onAutoApply && (
        <label className={`flex items-center gap-2 text-sm text-mute ${sheet ? 'min-h-11' : ''}`}>
          <input
            type="checkbox"
            className={sheet ? 'size-5' : ''}
            checked={autoApply ?? false}
            onChange={(e) => onAutoApply(e.target.checked)}
          />
          <span>{t('voice.autoApply')}</span>
        </label>
      )}
      {offer}
      {reading.kind === 'none' && <TypeInstead sheet={sheet} onType={onType} />}
      <div className={`flex flex-wrap items-center gap-2 ${sheet ? '[&>button]:h-12 [&>button]:flex-1 [&>button]:justify-center' : ''}`}>
        {ops.length > 0 && (
          <Button ref={apply} variant="primary" disabled={busy || selections.length === 0} onClick={() => onApply(selections)}>
            {t('voice.applyCount', { count: selections.length })}
          </Button>
        )}
        <Button ref={ops.length > 0 ? undefined : apply} onClick={onClose}>
          {t('voice.close')}
        </Button>
      </div>
    </div>
  );
}

/**
 * Not understood, but close (task 048 §5): "Did you mean …?" reads the suggested command when tapped, and the examples
 * follow what was tried, with keys from this workspace. Examples are only text: one could change an issue nobody picked.
 */
function NearMiss({ reading, sheet, onType }: { reading: VoiceInterpretation; sheet: boolean; onType(text: string): void }) {
  const { t } = useTranslation();
  // An API from before §5 sends no examples: no guidance, the rest of the card as before.
  const [first, second] = (reading.examples as string[] | undefined) ?? [];
  return (
    <>
      {reading.suggestion && (
        <Button
          onClick={() => onType(reading.suggestion!)}
          className={`h-auto! self-start py-1.5 text-left whitespace-normal! ${sheet ? 'min-h-12' : 'min-h-[var(--control)]'}`}
        >
          {t('voice.suggest', { command: reading.suggestion })}
        </Button>
      )}
      {first && <p className="text-sm text-mute">{t('voice.examples', { count: second ? 2 : 1, first, second })}</p>}
    </>
  );
}

/** A new issue or sprint: nothing to pick, it is made when applied. */
const isCreate = (op: VoiceOperation) => op.operation === 'createIssue' || op.operation === 'createSprint';

/** The proposal with the title as edited on the card; other changes as they were. */
function withTitle(op: VoiceOperation, edited: string): VoiceOperation {
  const title = edited.trim().replace(/\s+/g, ' ');
  return op.operation !== 'title' || title === op.value ? op : { ...op, value: title, valueDisplay: title, update: { title } };
}

function Diff({ op }: { op: VoiceOperation }) {
  const { t } = useTranslation();
  const date = useDate();
  const show = (value: string | null | undefined, display: string | null | undefined) => {
    if (value == null || value === 'none') return t('feed.none');
    if (op.operation === 'state') return t(`state.${value as IssueState}`);
    if (op.operation === 'estimate') return `${value} h`;
    return display ?? value;
  };
  if (op.operation === 'createSprint' && op.createSprint) {
    // "Jan 4 – Jan 17 2027": a year only when it isn't this one, and on both days when they differ.
    const { startDate, endDate } = op.createSprint;
    const [from, to] = [startDate.slice(0, 4), endDate.slice(0, 4)];
    const thisYear = String(new Date().getFullYear());
    return (
      <span>
        <span className="font-semibold">{op.value}</span>{' '}
        <span className="text-mute">
          {date(startDate)}
          {from === to ? '' : ` ${from}`} – {date(endDate)}
          {from === to && to === thisYear ? '' : ` ${to}`}
        </span>
      </span>
    );
  }
  if (op.operation === 'comment' || op.operation === 'createIssue') {
    return (
      <span>
        <span className="text-mute">{t(`meeting.op.${op.operation}`)}:</span> {op.value}
      </span>
    );
  }
  return (
    <span>
      <span className="text-mute">{t(`meeting.op.${op.operation}`)}:</span>{' '}
      {!op.needsIssue && <span className="text-mute line-through">{show(op.before, op.beforeDisplay)}</span>}
      {!op.needsIssue && ' → '}
      <span className="font-semibold">{show(op.value, op.valueDisplay)}</span>
    </span>
  );
}

function Blocked({ code }: { code: string }) {
  const { t } = useTranslation();
  const key = blockedKeys[code];
  if (!key) return <p role="alert">{t('voice.blocked.failed')}</p>;
  return (
    <div role="alert" className={`flex flex-col gap-1 rounded-r2 border p-3 ${code === 'ai_connection_rejected' ? 'border-bad' : 'border-warn'}`}>
      <span className="font-semibold">{t(`voice.blocked.${key}Title`)}</span>
      <span className="text-mute">{t(`voice.blocked.${key}`)}</span>
    </div>
  );
}

/**
 * "AI hours are used up" with the ask for more under it, from the month's usage in the meeting settings. Once Kupro adds
 * hours (the first request's are at once), the refreshed usage isn't spent and the card says the microphone is back.
 * The usage is fetched again when the card opens, so a cached answer from before can't say so too early; the ask stays
 * mounted, so the note can still follow a grant.
 */
function BudgetSpent({ workspace }: { workspace: string }) {
  const { t } = useTranslation();
  const settings = useMeetingSettings(workspace, { fresh: true });
  const usage = settings.data?.usage;
  // Only a fetch that succeeded since the card opened counts: a failed one keeps the cached usage but sets an error.
  const fresh = settings.isFetchedAfterMount && settings.isSuccess && !settings.isFetching;
  const back = fresh && usage != null && !usage.spent;
  return (
    <>
      {back ? (
        <p role="status" className="rounded-r2 border border-ok p-3" data-testid="hours-back">
          {t('voice.blocked.budgetBack')}
        </p>
      ) : (
        // Hours were added, but Kupro's limit for today is reached: tomorrow, not next month.
        <Blocked code={fresh && usage?.dailyLimit ? 'ai_daily_limit' : 'ai_budget_spent'} />
      )}
      <HoursAsk workspace={workspace} usage={usage} place="voice" />
    </>
  );
}

/** Typed text when talking didn't work: read the same way, with keyword matching when the model is off. */
function TypeInstead({ sheet, onType, focus }: { sheet: boolean; onType(text: string): void; focus?: boolean }) {
  const { t } = useTranslation();
  const [text, setText] = useState('');
  return (
    <form
      className="mt-3 flex gap-2"
      onSubmit={(e) => {
        e.preventDefault();
        if (text.trim()) onType(text.trim());
      }}
    >
      <input
        value={text}
        // With the microphone off, typing is the way on: the field takes focus, so a keyboard user needn't tab to it.
        autoFocus={focus}
        onChange={(e) => setText(e.target.value)}
        aria-label={t('voice.typeLabel')}
        placeholder={t('voice.typePlaceholder')}
        className={`min-w-0 flex-1 rounded-r1 border border-line bg-panel px-2 ${sheet ? 'h-12' : 'h-[var(--control)]'}`}
      />
      <Button type="submit" disabled={!text.trim()} className={sheet ? 'h-12!' : ''}>
        {t('voice.send')}
      </Button>
    </form>
  );
}

function Footer({ sheet, onClose }: { sheet: boolean; onClose(): void }) {
  const { t } = useTranslation();
  return (
    <div className="mt-3 flex">
      <Button onClick={onClose} className={sheet ? 'h-12! flex-1 justify-center' : 'ml-auto'}>
        {t('voice.close')}
      </Button>
    </div>
  );
}

/** "Tidy up?": the dictated words with spelling and punctuation fixed, as a suggestion. Nothing changes unless accepted. */
function Tidy({ said, tidied, sheet, onTidy }: { said: string; tidied: string; sheet: boolean; onTidy(accept: boolean): void }) {
  const { t } = useTranslation();
  const accept = useRef<HTMLButtonElement>(null);
  useEffect(() => accept.current?.focus(), []);
  return (
    <div className="flex flex-col gap-2">
      <span className="font-semibold">{t('voice.tidy.title')}</span>
      <span className="text-sm text-mute">{t('voice.tidy.hint')}</span>
      <p className="rounded-r1 border border-line bg-sunk p-2" data-testid="tidy-diff">
        {tidyDiff(said, tidied).map((part, i) =>
          part.kind === 'removed' ? (
            <del key={i} className="text-bad">
              {part.text}
            </del>
          ) : part.kind === 'added' ? (
            <ins key={i} className="text-ok no-underline">
              {part.text}
            </ins>
          ) : (
            <span key={i}>{part.text}</span>
          ),
        )}
      </p>
      <div className={`flex flex-wrap gap-2 ${sheet ? '[&>button]:h-12 [&>button]:flex-1 [&>button]:justify-center' : ''}`}>
        <Button ref={accept} variant="primary" onClick={() => onTidy(true)}>
          {t('voice.tidy.accept')}
        </Button>
        <Button onClick={() => onTidy(false)}>{t('voice.tidy.keep')}</Button>
      </div>
    </div>
  );
}
