import { Layers, Puzzle, SquareCheck, type LucideIcon } from 'lucide-react';
import { useEffect, useLayoutEffect, useRef, useState, type ButtonHTMLAttributes, type ReactNode, type Ref } from 'react';
import { useTranslation } from 'react-i18next';
import type { IssuePriority, IssueState, IssueType, MemberRef } from '../api/gen/types.gen';
import { Tooltip } from './Tooltip';

const stateColor: Record<IssueState, string> = {
  backlog: 'text-mute',
  todo: 'text-ink',
  inProgress: 'text-prog',
  inReview: 'text-rev',
  done: 'text-ok',
  canceled: 'text-mute',
};

/** 14 px ring; the shape encodes the state, the name is the label (design guide). */
export function StatusRing({ state, className = '' }: { state: IssueState; className?: string }) {
  const { t } = useTranslation();
  const c = 7;
  const r = 5.6;
  return (
    <svg
      width="14"
      height="14"
      viewBox="0 0 14 14"
      role="img"
      aria-label={t(`state.${state}`)}
      className={`shrink-0 ${stateColor[state]} ${className}`}
    >
      {state === 'backlog' && (
        <circle cx={c} cy={c} r={r} fill="none" stroke="currentColor" strokeWidth="1.6" strokeDasharray="2.2 1.8" />
      )}
      {(state === 'todo' || state === 'inProgress' || state === 'inReview' || state === 'canceled') && (
        <circle cx={c} cy={c} r={r} fill="none" stroke="currentColor" strokeWidth="1.6" />
      )}
      {state === 'inProgress' && <path d={`M${c} ${c - 3.2}A3.2 3.2 0 0 1 ${c} ${c + 3.2}Z`} fill="currentColor" />}
      {state === 'inReview' && (
        <path d={`M${c} ${c}V${c - 3.2}A3.2 3.2 0 1 1 ${c - 3.2} ${c}Z`} fill="currentColor" />
      )}
      {state === 'done' && (
        <>
          <circle cx={c} cy={c} r={6.4} fill="currentColor" />
          <path d="M4.3 7.2l1.8 1.8 3.6-3.8" fill="none" className="stroke-panel" strokeWidth="1.6" strokeLinecap="round" />
        </>
      )}
      {state === 'canceled' && (
        <path d="M5 5l4 4M9 5l-4 4" stroke="currentColor" strokeWidth="1.4" strokeLinecap="round" />
      )}
    </svg>
  );
}

/** Epic/Feature tag; tasks stay untagged so the common case is quiet. */
export function TypeTag({ type }: { type: IssueType }) {
  const { t } = useTranslation();
  if (type === 'task') return null;
  const tone = type === 'epic' ? 'text-rev bg-rev/14' : 'text-acc-ink bg-acc-ink/14';
  return (
    <span className={`inline-flex h-4 shrink-0 items-center rounded-r1 px-1 text-sm font-semibold ${tone}`}>
      {t(`type.${type}`)}
    </span>
  );
}

const typeIcon: Record<IssueType, { Icon: LucideIcon; tone: string }> = {
  task: { Icon: SquareCheck, tone: 'text-mute' },
  feature: { Icon: Puzzle, tone: 'text-acc-ink' },
  epic: { Icon: Layers, tone: 'text-rev' },
};

/** 14 px glyph per type, for pickers and property rows; same tones as TypeTag. */
export function TypeIcon({ type }: { type: IssueType }) {
  const { Icon, tone } = typeIcon[type];
  return <Icon size={14} strokeWidth={1.5} aria-hidden="true" className={`shrink-0 ${tone}`} />;
}

/**
 * A label; cut off at 128 px unless `wrap`. A cut-off pill is focusable and shows its full name in a tooltip
 * (task 068).
 */
export function LabelPill({ name, wrap = false }: { name: string; wrap?: boolean }) {
  const dot = name === 'bug' ? 'bg-bad' : 'bg-mute';
  const text = useRef<HTMLSpanElement>(null);
  const [cut, setCut] = useState(false);
  useLayoutEffect(() => {
    const el = text.current;
    if (!el || wrap) return setCut(false);
    const check = () => setCut(el.scrollWidth > el.clientWidth);
    check();
    if (typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(check);
    observer.observe(el);
    return () => observer.disconnect();
  }, [name, wrap]);

  return (
    <Tooltip text={cut ? name : null}>
      <span
        tabIndex={cut ? 0 : undefined}
        className={`inline-flex min-h-[19px] shrink-0 items-center gap-1.5 rounded-full border border-line px-2 text-xs text-mute ${wrap ? 'max-w-full' : 'max-w-32'}`}
      >
        <span className={`size-1.5 shrink-0 rounded-full ${dot}`} aria-hidden="true" />
        <span data-sensitive ref={text} className={wrap ? 'min-w-0 break-words' : 'truncate'}>
          {name}
        </span>
      </span>
    </Tooltip>
  );
}

/** At most two labels, then +N (design guide): its tooltip names the rest, a click lists them all. */
export function Labels({ names }: { names: string[] }) {
  if (names.length === 0) return null;
  return (
    <span className="flex items-center gap-1">
      {names.slice(0, 2).map((n) => (
        <LabelPill key={n} name={n} />
      ))}
      {names.length > 2 && <MoreLabels names={names} />}
    </span>
  );
}

function MoreLabels({ names }: { names: string[] }) {
  const { t } = useTranslation();
  const [at, setAt] = useState<{ x: number; y: number } | null>(null);
  const root = useRef<HTMLSpanElement>(null);
  const hidden = names.slice(2);

  useEffect(() => {
    if (!at) return;
    const onDown = (e: MouseEvent) => !root.current?.contains(e.target as Node) && setAt(null);
    document.addEventListener('mousedown', onDown);
    return () => document.removeEventListener('mousedown', onDown);
  }, [at]);

  return (
    // Inside a row or card that opens its issue: a click here only opens the list. Escape closes the list alone.
    <span
      ref={root}
      onClick={(e) => e.stopPropagation()}
      onKeyDown={(e) => {
        if (e.key === 'Escape' && at) {
          e.stopPropagation();
          setAt(null);
        }
      }}
    >
      <Tooltip text={at ? null : hidden.join(', ')}>
        <button
          type="button"
          aria-haspopup="dialog"
          aria-expanded={!!at}
          aria-label={t('issue.moreLabels', { count: hidden.length })}
          onClick={(e) => {
            const r = e.currentTarget.getBoundingClientRect();
            // From the right edge: labels sit at a row's end, so the list opens leftwards with room for full names.
            setAt(at ? null : { x: window.innerWidth - r.right, y: r.bottom });
          }}
          className="rounded-r1 px-0.5 text-xs text-mute hover:bg-sel hover:text-ink"
        >
          +{hidden.length}
        </button>
      </Tooltip>
      {at && (
        <span
          role="dialog"
          aria-label={t('issue.labels')}
          style={{ right: at.x, top: at.y + 4 }}
          className="fixed z-50 flex w-max max-w-xs flex-wrap gap-1 rounded-r2 border border-line bg-panel p-2 shadow-float"
        >
          {names.map((n) => (
            <LabelPill key={n} name={n} wrap />
          ))}
        </span>
      )}
    </span>
  );
}

const avatarTones = ['bg-proj-verdigris', 'bg-proj-copper', 'bg-proj-plum', 'bg-proj-moss', 'bg-proj-fjord', 'bg-proj-slate'];

/** Humans: initials in a circle. Agents: rounded square with >_ (design guide). Unassigned: dashed circle. */
export function Avatar({ member, size = 26 }: { member: MemberRef | null | undefined; size?: number }) {
  const { t } = useTranslation();
  // Initials scale with the circle: 40 % of its size (10 px in the default 26 px avatar), never under 9 px.
  const box = { width: size, height: size, fontSize: Math.max(9, Math.round(size * 0.4)) };
  if (!member) {
    return (
      <span
        style={box}
        className="inline-block shrink-0 rounded-full border border-dashed border-line"
        role="img"
        aria-label={t('issue.unassigned')}
      />
    );
  }

  if (member.kind === 'agent') {
    return (
      <span
        style={box}
        title={member.name}
        data-sensitive
        role="img"
        aria-label={t('issue.agent', { name: member.name })}
        className="inline-flex shrink-0 items-center justify-center rounded-[6px] bg-ink font-mono text-bg"
      >
        &gt;_
      </span>
    );
  }

  const initials = member.name
    .split(/\s+/)
    .map((p) => p[0])
    .join('')
    .slice(0, 2)
    .toUpperCase();
  const tone = avatarTones[[...member.id].reduce((h, ch) => (h * 31 + ch.charCodeAt(0)) >>> 0, 7) % avatarTones.length];
  return (
    <span
      style={box}
      title={member.name}
      data-sensitive
      role="img"
      aria-label={member.name}
      className={`inline-flex shrink-0 items-center justify-center rounded-full font-semibold text-on-acc ${tone}`}
    >
      {initials}
    </span>
  );
}

const priorityBars: Record<IssuePriority, number> = { none: 0, low: 1, medium: 2, high: 3, urgent: 4 };

export function PriorityIcon({ priority }: { priority: IssuePriority }) {
  const { t } = useTranslation();
  const level = priorityBars[priority];
  if (priority === 'urgent') {
    return (
      <span role="img" aria-label={t('priority.urgent')} className="inline-flex size-3.5 items-center justify-center rounded-[3px] bg-bad text-[9px] font-bold text-on-acc">
        !
      </span>
    );
  }

  return (
    <svg width="14" height="14" viewBox="0 0 14 14" role="img" aria-label={t(`priority.${priority}`)} className="shrink-0 text-mute">
      {[0, 1, 2].map((i) => (
        <rect
          key={i}
          x={2 + i * 4}
          y={10 - i * 3}
          width="2.6"
          height={3 + i * 3}
          rx="0.6"
          fill="currentColor"
          opacity={i < level ? 1 : 0.25}
        />
      ))}
    </svg>
  );
}

export function Kbd({ children }: { children: ReactNode }) {
  return <kbd>{children}</kbd>;
}

type Variant = 'primary' | 'secondary' | 'ghost' | 'danger';

const variants: Record<Variant, string> = {
  primary: 'bg-acc text-on-acc font-semibold hover:brightness-110',
  secondary: 'bg-panel border border-line text-ink hover:bg-sel',
  ghost: 'text-mute hover:bg-sel hover:text-ink',
  // Only inside a confirm dialog (design guide).
  danger: 'bg-bad text-on-acc font-semibold hover:brightness-110',
};

export function Button({
  variant = 'secondary',
  className = '',
  ...props
}: ButtonHTMLAttributes<HTMLButtonElement> & { variant?: Variant; ref?: Ref<HTMLButtonElement> }) {
  return (
    <button
      type="button"
      {...props}
      className={`inline-flex h-[var(--control)] items-center gap-2 rounded-r1 px-3 whitespace-nowrap transition-colors duration-[var(--dur-1)] disabled:opacity-50 ${variants[variant]} ${className}`}
    />
  );
}
