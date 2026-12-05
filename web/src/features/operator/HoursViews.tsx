import { useInfiniteQuery, useMutation, useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import {
  declineAiHoursMutation,
  getOperatorAiUsageOptions,
  grantAiHoursMutation,
  listOperatorHoursRequestsInfiniteOptions,
} from '../../api/gen/@tanstack/react-query.gen';
import type { HoursRequestStatus, OperatorAiUsage, OperatorHoursRequest, OperatorUsageMonthPoint, OperatorUsageRow } from '../../api/gen/types.gen';
import { Dialog } from '../../components/Dialog';
import { useToast } from '../../components/Toasts';
import { Button } from '../../components/ui';
import { useDate, useDateTime, useHours } from '../../lib/format';
import { problemCode } from '../ai/ai';
import { paging, useRefresh } from './lists';
import { Chip, field, Head, More, Table, td, th } from './parts';

const statusTone: Record<HoursRequestStatus, 'mute' | 'ok' | 'warn'> = { open: 'warn', granted: 'ok', declined: 'mute' };
const presets = [0.25, 0.5, 1] as const;
const card = 'flex flex-col gap-3 rounded-r2 border border-line bg-panel p-4';

/** "Dec", "Nov": a request's or a report's month, from its first day. */
function useMonth(style: 'short' | 'long' = 'short') {
  const { i18n } = useTranslation();
  const format = new Intl.DateTimeFormat(i18n.language, { month: style, ...(style === 'long' ? { year: 'numeric' } : {}), timeZone: 'UTC' });
  return (period: string) => format.format(new Date(period));
}

/**
 * Hours requests (task 043, prototype 03 Queue): one request at a time, oldest open first, beside the list. The
 * workspace's last three months and the beta's median help decide; presets grant at once, "Other…" and "Decline…"
 * ask for a reply. Counts and the asker's own note only, never workspace content.
 */
export function HoursRequests() {
  const { t } = useTranslation();
  const toast = useToast();
  const refresh = useRefresh();
  const month = useMonth();
  const date = useDate();
  const [all, setAll] = useState(false);
  const [selected, setSelected] = useState<string | null>(null);
  const [dialog, setDialog] = useState<'grant' | 'decline' | null>(null);
  const list = useInfiniteQuery({ ...listOperatorHoursRequestsInfiniteOptions({ query: all ? {} : { status: 'open' } }), ...paging });
  const page = list.data?.pages[0];
  const rows = list.data?.pages.flatMap((p) => p.items) ?? [];
  const current = rows.find((r) => r.id === selected) ?? rows[0];

  // Returned to onSuccess, so the buttons stay busy until the refetched queue no longer shows the request as open.
  const done = (message: string) => {
    setDialog(null);
    toast.info(message);
    return refresh();
  };
  const grant = useMutation({
    ...grantAiHoursMutation(),
    onSuccess: (r) => done(t('operator.hours.grantedToast', { count: r.grants.at(-1)?.hours ?? 0, workspace: r.workspaceName })),
    // A grant since this was loaded (granted, then reopened): show the request as it is now before the operator adds more.
    onError: (e) => {
      if (problemCode(e) !== 'hours_request_changed') return toast.error(t('operator.failed'));
      setDialog(null);
      toast.error(t('operator.hours.changed'));
      return refresh();
    },
  });
  const decline = useMutation({
    ...declineAiHoursMutation(),
    onSuccess: () => done(t('operator.hours.declinedToast')),
    onError: () => toast.error(t('operator.failed')),
  });

  return (
    <section>
      <Head title={t('operator.nav.hours')} sub={t('operator.hours.lede', { count: page?.open ?? 0 })}>
        <label className="flex items-center gap-2 text-sm">
          <input type="checkbox" checked={all} onChange={(e) => setAll(e.target.checked)} />
          {t('operator.hours.showDecided')}
        </label>
      </Head>
      <div className="grid gap-4 md:grid-cols-[minmax(0,18rem)_minmax(0,1fr)]">
        <div className="flex flex-col gap-1">
          <ul className="flex flex-col gap-1" aria-label={t('operator.nav.hours')}>
            {rows.map((r) => (
              <li key={r.id}>
                <button
                  type="button"
                  aria-current={r.id === current?.id}
                  onClick={() => setSelected(r.id)}
                  data-testid="hours-request"
                  className="flex w-full flex-col items-start gap-0.5 rounded-r1 border border-line bg-panel p-2.5 text-left aria-[current=true]:border-acc aria-[current=true]:bg-sel"
                >
                  <span className="flex w-full items-center gap-2">
                    <b className="truncate">{r.workspaceName}</b>
                    <span className="ml-auto">
                      <Chip tone={statusTone[r.status]}>{t(`operator.hours.status.${r.status}`)}</Chip>
                    </span>
                  </span>
                  <span className="text-xs text-mute">
                    {[month(r.period), r.ranOutAt ? t('operator.hours.ranOutOn', { date: date(r.ranOutAt) }) : null, t('operator.hours.asked', { count: r.askers.length })]
                      .filter(Boolean)
                      .join(' · ')}
                  </span>
                </button>
              </li>
            ))}
          </ul>
          {list.isSuccess && rows.length === 0 && <p className="p-6 text-center text-mute">{t(all ? 'operator.empty' : 'operator.hours.nothingOpen')}</p>}
          <More query={list} />
        </div>
        {current && page && (
          <Detail
            request={current}
            median={page.medianHoursPerSeat}
            perSeat={page.hoursPerSeat}
            busy={grant.isPending || decline.isPending}
            onGrant={(hours) => grant.mutate({ path: { id: current.id }, body: { hours, grantsSeen: current.grants.length } })}
            onOther={() => setDialog('grant')}
            onDecline={() => setDialog('decline')}
          />
        )}
      </div>
      {dialog === 'grant' && current && (
        <GrantDialog
          request={current}
          busy={grant.isPending}
          onClose={() => setDialog(null)}
          onGrant={(hours, note) => grant.mutate({ path: { id: current.id }, body: { hours, grantsSeen: current.grants.length, ...(note ? { note } : {}) } })}
        />
      )}
      {dialog === 'decline' && current && (
        <DeclineDialog
          request={current}
          busy={decline.isPending}
          onClose={() => setDialog(null)}
          onDecline={(note) => decline.mutate({ path: { id: current.id }, body: { note } })}
        />
      )}
    </section>
  );
}

function Detail({
  request: r,
  median,
  perSeat,
  busy,
  onGrant,
  onOther,
  onDecline,
}: {
  request: OperatorHoursRequest;
  median: number;
  perSeat: number;
  busy: boolean;
  onGrant(hours: number): void;
  onOther(): void;
  onDecline(): void;
}) {
  const { t } = useTranslation();
  const hours = useHours();
  const date = useDate();
  const time = useDateTime();
  const used = r.seats > 0 ? r.hoursUsed / r.seats : 0;
  const snapshot: [string, string][] = [
    [t('operator.col.seats'), String(r.seats)],
    [t('operator.hours.included'), hours(r.hoursIncluded)],
    [t('operator.hours.grantedEarlier'), r.hoursGranted > 0 ? hours(r.hoursGranted) : '–'],
    [t('operator.hours.used'), hours(r.hoursUsed)],
    [t('operator.hours.meetings'), hours(r.meetingHours)],
    [t('operator.hours.voice'), hours(r.voiceHours)],
    [t('operator.hours.reached80'), r.reached80At ? date(r.reached80At) : '–'],
    [t('operator.hours.ranOut'), r.ranOutAt ? date(r.ranOutAt) : '–'],
    [t('operator.hours.meetingCount'), String(r.meetings)],
  ];

  return (
    <article className={card} data-testid="hours-detail" aria-label={r.workspaceName}>
      <div className="flex flex-wrap items-center gap-2">
        <h2 className="font-display text-lg font-semibold">{r.workspaceName}</h2>
        <span className="font-mono text-xs text-mute">{r.workspaceSlug}</span>
        <span className="ml-auto">
          <Chip tone={statusTone[r.status]}>{t(`operator.hours.status.${r.status}`)}</Chip>
        </span>
      </div>
      <div className="flex flex-wrap items-end gap-6">
        <Months months={r.months} />
        <div>
          <div className="font-display text-2xl font-bold">{hours(used)}</div>
          <div className="text-xs text-mute">{t('operator.hours.perSeat', { included: hours(perSeat), median: hours(median) })}</div>
        </div>
      </div>
      <dl className="grid grid-cols-2 gap-x-4 gap-y-1 text-sm sm:grid-cols-3">
        {snapshot.map(([k, v]) => (
          <div key={k} className="flex justify-between gap-2 border-b border-line py-1">
            <dt className="text-mute">{k}</dt>
            <dd className="tabular-nums">{v}</dd>
          </div>
        ))}
      </dl>
      <ul className="flex flex-col gap-2 text-sm">
        {r.askers.map((a) => (
          <li key={`${a.name}-${a.at}`} className="flex flex-col gap-0.5">
            <span className="text-mute">
              {t(a.viaAgent ? 'operator.hours.askedByAgent' : 'operator.hours.askedBy', { name: a.name, time: time(a.at) })}
            </span>
            {a.note && <blockquote className="border-l-2 border-line pl-2.5">“{a.note}”</blockquote>}
          </li>
        ))}
      </ul>
      {r.grants.length > 0 && (
        <ul className="flex flex-col gap-0.5 text-sm text-mute">
          {r.grants.map((g) => (
            <li key={g.at}>
              {t(g.by ? 'operator.hours.grantLine' : 'operator.hours.grantLineAutomatic', { count: g.hours, by: g.by, date: date(g.at) })}
              {g.note ? ` “${g.note}”` : ''}
            </li>
          ))}
        </ul>
      )}
      {r.status === 'open' ? (
        <>
          <div className="flex flex-wrap items-center gap-2">
            {presets.map((f) => {
              const h = Math.min(100, Math.max(1, Math.round(r.hoursIncluded * f)));
              return (
                <Button key={f} disabled={busy} onClick={() => onGrant(h)}>
                  {t('operator.hours.preset', { percent: f * 100, count: h })}
                </Button>
              );
            })}
            <Button variant="ghost" disabled={busy} onClick={onOther}>
              {t('operator.hours.other')}
            </Button>
            <span className="flex-1" />
            <Button variant="ghost" className="text-bad" disabled={busy} onClick={onDecline}>
              {t('operator.hours.decline')}
            </Button>
          </div>
          <p className="text-xs text-mute">{t('operator.hours.presetHint', { date: date(nextMonth(r.period)) })}</p>
        </>
      ) : (
        r.status === 'declined' && (
          <p className="text-sm text-mute">
            {t('operator.hours.declinedLine', { date: r.decidedAt ? date(r.decidedAt) : '' })}
            {r.reply ? ` “${r.reply}”` : ''}
          </p>
        )
      )}
    </article>
  );
}

/** The 1st of the month after a request's month: when its grants end. */
function nextMonth(period: string) {
  const d = new Date(period);
  // A calendar day (YYYY-MM-DD): useDate shows those as the day itself in every time zone.
  return new Date(Date.UTC(d.getUTCFullYear(), d.getUTCMonth() + 1, 1)).toISOString().slice(0, 10);
}

/** Three months of Kupro-paid hours as columns, each with its allowance (granted hours included) as a line. */
function Months({ months }: { months: OperatorUsageMonthPoint[] }) {
  const { t } = useTranslation();
  const hours = useHours();
  const month = useMonth();
  const top = Math.max(1, ...months.map((m) => Math.max(m.hoursUsed, m.hoursIncluded)));
  return (
    <div
      role="img"
      aria-label={months.map((m) => t('operator.hours.monthPoint', { month: month(m.period), used: hours(m.hoursUsed), included: hours(m.hoursIncluded) })).join('; ')}
      className="flex items-end gap-3"
    >
      {months.map((m) => (
        <div key={m.period} className="flex flex-col items-center gap-1">
          <span className="font-mono text-xs">{hours(m.hoursUsed)}</span>
          <div className="relative h-20 w-7 overflow-hidden rounded-r1 bg-sunk">
            <div
              className={`absolute inset-x-0 bottom-0 ${m.hoursIncluded > 0 && m.hoursUsed >= m.hoursIncluded ? 'bg-warn' : 'bg-acc'}`}
              style={{ height: `${(m.hoursUsed / top) * 100}%` }}
            />
            {m.hoursIncluded > 0 && <div className="absolute inset-x-0 border-t-2 border-ink" style={{ bottom: `${(m.hoursIncluded / top) * 100}%` }} />}
          </div>
          <span className="text-xs text-mute">{month(m.period)}</span>
        </div>
      ))}
    </div>
  );
}

function GrantDialog({
  request: r,
  busy,
  onClose,
  onGrant,
}: {
  request: OperatorHoursRequest;
  busy: boolean;
  onClose(): void;
  onGrant(hours: number, note: string): void;
}) {
  const { t } = useTranslation();
  const date = useDate();
  const [hours, setHours] = useState(String(Math.max(1, Math.round(r.hoursIncluded / 2))));
  const [note, setNote] = useState('');
  const n = Number(hours);
  const valid = Number.isInteger(n) && n >= 1 && n <= 100;
  const until = date(nextMonth(r.period));
  return (
    <Dialog label={t('operator.hours.grantTitle', { workspace: r.workspaceName })} focusKey="hours" onClose={onClose}>
      <form
        className="flex flex-col gap-3"
        onSubmit={(e) => {
          e.preventDefault();
          if (valid) onGrant(n, note.trim());
        }}
      >
        <h2 className="font-display text-md font-semibold">{t('operator.hours.grantTitle', { workspace: r.workspaceName })}</h2>
        <label className="flex flex-col gap-1">
          <span className="text-xs text-mute">{t('operator.hours.grantHours', { date: until })}</span>
          <input data-autofocus type="number" min={1} max={100} step={1} required value={hours} onChange={(e) => setHours(e.target.value)} className={`${field} w-28`} />
        </label>
        <label className="flex flex-col gap-1">
          <span className="text-xs text-mute">{t('operator.hours.replyOptional')}</span>
          <textarea rows={3} maxLength={500} value={note} onChange={(e) => setNote(e.target.value)} className={`${field} h-auto py-1.5`} />
        </label>
        {valid && <p className="text-sm text-mute">{t('operator.hours.grantPreview', { count: n, workspace: r.workspaceName, date: until })}</p>}
        <div className="flex justify-end gap-2">
          <Button onClick={onClose}>{t('operator.cancel')}</Button>
          <Button variant="primary" type="submit" disabled={busy || !valid}>
            {t('operator.hours.grant')}
          </Button>
        </div>
      </form>
    </Dialog>
  );
}

function DeclineDialog({
  request: r,
  busy,
  onClose,
  onDecline,
}: {
  request: OperatorHoursRequest;
  busy: boolean;
  onClose(): void;
  onDecline(note: string): void;
}) {
  const { t } = useTranslation();
  const [note, setNote] = useState('');
  return (
    <Dialog label={t('operator.hours.declineTitle', { workspace: r.workspaceName })} focusKey="reply" onClose={onClose}>
      <form
        className="flex flex-col gap-3"
        onSubmit={(e) => {
          e.preventDefault();
          if (note.trim()) onDecline(note.trim());
        }}
      >
        <h2 className="font-display text-md font-semibold">{t('operator.hours.declineTitle', { workspace: r.workspaceName })}</h2>
        <label className="flex flex-col gap-1">
          <span className="text-xs text-mute">{t('operator.hours.replyRequired')}</span>
          <textarea data-autofocus rows={3} required maxLength={500} value={note} onChange={(e) => setNote(e.target.value)} className={`${field} h-auto py-1.5`} />
        </label>
        <div className="flex justify-end gap-2">
          <Button onClick={onClose}>{t('operator.cancel')}</Button>
          <Button variant="primary" type="submit" disabled={busy || !note.trim()}>
            {t('operator.hours.declineSend')}
          </Button>
        </div>
      </form>
    </Dialog>
  );
}

/**
 * Usage (task 043, prototype 03 Chart): Kupro-paid AI hours per seat per workspace and month, for setting the price and
 * the hours per seat. The month's numbers first, then a bar per workspace against the included hours, the rows folded
 * below, and the same CSV as `kupro operator usage --csv`.
 */
export function AiUsage() {
  const { t, i18n } = useTranslation();
  const hours = useHours();
  const month = useMonth('long');
  const date = useDate();
  const [index, setIndex] = useState(0);
  const { data, isSuccess } = useQuery(getOperatorAiUsageOptions({ query: { months: 6 } }));
  const euro = new Intl.NumberFormat(i18n.language, { style: 'currency', currency: 'EUR' });
  const current = data?.months[index];
  const s = current?.summary;

  return (
    <section>
      <Head title={t('operator.nav.usage')} sub={data ? t('operator.usage.lede', { euro: euro.format(Number(data.euroPerHour)) }) : undefined}>
        {data && data.months.length > 0 && (
          <>
            <select aria-label={t('operator.usage.month')} value={index} onChange={(e) => setIndex(Number(e.target.value))} className={field}>
              {data.months.map((m, i) => (
                <option key={m.period} value={i}>
                  {month(m.period)}
                </option>
              ))}
            </select>
            <Button onClick={() => download(data)}>{t('operator.usage.csv')}</Button>
          </>
        )}
      </Head>
      {isSuccess && !current && <p className="p-10 text-center text-mute">{t('operator.usage.noBudget')}</p>}
      {current && s && data && (
        <div className="flex flex-col gap-4">
          <div className="grid grid-cols-2 gap-3 lg:grid-cols-4" data-testid="usage-stats">
            <Stat label={t('operator.usage.median')} value={hours(s.medianHoursPerSeat)} hint={t('operator.usage.ofIncluded', { hours: hours(data.hoursPerSeat) })} />
            <Stat label={t('operator.usage.p90')} value={hours(s.p90HoursPerSeat)} hint={t('operator.usage.perSeat')} />
            <Stat
              label={t('operator.usage.ranOut')}
              value={t('operator.ofLimit', { count: s.ranOut, limit: s.onKuproHours })}
              hint={s.medianRanOutDay != null ? t('operator.usage.ranOutDay', { day: s.medianRanOutDay }) : t('operator.usage.onKupro')}
            />
            <Stat
              label={t('operator.usage.costPerSeat')}
              value={euro.format(Number(s.kuproEuroPerSeat))}
              hint={t('operator.usage.costHint', { euro: euro.format(Number(s.kuproEuro)), requests: s.requests, granted: hours(s.hoursGranted) })}
            />
          </div>
          <Chart rows={current.rows} included={data.hoursPerSeat} />
          <details className="rounded-r2 border border-line bg-panel">
            <summary className="cursor-pointer p-3 text-sm">{t('operator.usage.rows', { count: current.rows.length })}</summary>
            <Table
              empty={current.rows.length === 0}
              head={
                <>
                  <th className={th}>{t('operator.col.workspace')}</th>
                  {(['seats', 'included', 'granted', 'used', 'ownKey', 'perSeat', 'meetings', 'voice', 'kuproPaid', 'ranOut', 'asks'] as const).map((c) => (
                    <th key={c} className={`${th} ${c === 'ranOut' ? '' : 'text-right'}`}>
                      {t(`operator.usage.col.${c}`)}
                    </th>
                  ))}
                </>
              }
            >
              {current.rows.map((r) => (
                <tr key={r.slug} data-testid="usage-row">
                  <td className={td}>
                    <b>{r.name}</b> <span className="font-mono text-mute">{r.slug}</span>
                  </td>
                  <td className={`${td} text-right tabular-nums`}>{r.seats}</td>
                  <td className={`${td} text-right tabular-nums`}>{hours(r.hoursIncluded)}</td>
                  <td className={`${td} text-right tabular-nums`}>{r.hoursGranted > 0 ? `+${hours(r.hoursGranted)}` : '–'}</td>
                  <td className={`${td} text-right tabular-nums`}>{hours(r.hoursUsed)}</td>
                  <td className={`${td} text-right tabular-nums`}>{r.ownKeyHours > 0 ? hours(r.ownKeyHours) : '–'}</td>
                  <td className={`${td} text-right tabular-nums`}>{hours(r.hoursPerSeat)}</td>
                  <td className={`${td} text-right tabular-nums`}>{hours(r.meetingHours)}</td>
                  <td className={`${td} text-right tabular-nums`}>{hours(r.voiceHours)}</td>
                  <td className={`${td} text-right tabular-nums`}>{euro.format(Number(r.kuproEuro))}</td>
                  <td className={td}>{r.ranOutAt ? date(r.ranOutAt) : '–'}</td>
                  <td className={`${td} text-right tabular-nums`}>{r.requests || ''}</td>
                </tr>
              ))}
            </Table>
          </details>
          <p className="text-xs text-mute">{t('operator.usage.ownKeyHint')}</p>
        </div>
      )}
    </section>
  );
}

function Stat({ label, value, hint }: { label: string; value: string; hint: string }) {
  return (
    <div className="flex flex-col gap-0.5 rounded-r2 border border-line bg-panel p-3">
      <span className="text-xs text-mute">{label}</span>
      <span className="font-display text-xl font-bold tabular-nums">{value}</span>
      <span className="text-xs text-mute">{hint}</span>
    </div>
  );
}

/** Hours per seat as a bar per workspace, against the included hours per seat as a line. */
function Chart({ rows, included }: { rows: OperatorUsageRow[]; included: number }) {
  const { t } = useTranslation();
  const hours = useHours();
  const value = (r: OperatorUsageRow) => (r.hoursUsed > 0 || r.seats === 0 ? r.hoursPerSeat : r.ownKeyHours / r.seats);
  const top = Math.max(included * 1.25, ...rows.map(value));
  const kind = (r: OperatorUsageRow) => (r.hoursUsed === 0 && r.ownKeyHours > 0 ? 'own' : r.ranOutAt ? 'out' : 'kupro');
  const tone = { kupro: 'bg-acc', out: 'bg-warn', own: 'bg-rev' } as const;
  if (rows.length === 0) return <p className="p-10 text-center text-mute">{t('operator.empty')}</p>;
  return (
    <figure className={card} data-testid="usage-chart">
      <figcaption className="flex flex-wrap gap-4 text-xs text-mute">
        {(['kupro', 'out', 'own'] as const).map((k) => (
          <span key={k} className="flex items-center gap-1.5">
            <i className={`inline-block size-2.5 rounded-full ${tone[k]}`} />
            {t(`operator.usage.legend.${k}`)}
          </span>
        ))}
        <span className="flex items-center gap-1.5">
          <i className="inline-block h-3 border-l-2 border-ink" />
          {t('operator.usage.legend.included', { hours: hours(included) })}
        </span>
      </figcaption>
      <ul className="flex flex-col gap-1.5">
        {rows.map((r) => (
          <li key={r.slug} className="grid grid-cols-[minmax(0,12rem)_minmax(0,1fr)_4rem] items-center gap-3 text-sm">
            <span className="truncate">
              {r.name} <span className="text-xs text-mute">{r.seats}</span>
            </span>
            <div
              role="img"
              aria-label={t('operator.usage.bar', { workspace: r.name, hours: hours(value(r)), kind: t(`operator.usage.legend.${kind(r)}`) })}
              className="relative h-3 rounded-r1 bg-sunk"
            >
              <div className={`h-full rounded-r1 ${tone[kind(r)]}`} style={{ width: `${(value(r) / top) * 100}%` }} />
              <div className="absolute -inset-y-1 border-l-2 border-ink" style={{ left: `${(included / top) * 100}%` }} />
            </div>
            <span className="text-right font-mono text-xs">{hours(value(r))}</span>
          </li>
        ))}
      </ul>
    </figure>
  );
}

/** The report as CSV, every month: the same columns as `kupro operator usage --csv`. */
function download(usage: OperatorAiUsage) {
  const cell = (v: string | number | null | undefined) => {
    const s = v == null ? '' : String(v);
    return /[",\n]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s;
  };
  const day = (v: string | null | undefined) => (v ? v.slice(0, 10) : '');
  const lines = [
    'month,workspace,seats,hours_included,hours_granted,hours_used,meeting_hours,voice_hours,hours_per_seat,kupro_euro,own_key_hours,reached_80,ran_out,requests',
    ...usage.months.flatMap((m) =>
      m.rows.map((r) =>
        [m.period, r.slug, r.seats, r.hoursIncluded, r.hoursGranted, r.hoursUsed, r.meetingHours, r.voiceHours, r.hoursPerSeat, Number(r.kuproEuro).toFixed(2), r.ownKeyHours, day(r.reached80At), day(r.ranOutAt), r.requests]
          .map(cell)
          .join(','),
      ),
    ),
  ];
  const url = URL.createObjectURL(new Blob([lines.join('\n') + '\n'], { type: 'text/csv' }));
  const a = document.createElement('a');
  a.href = url;
  a.download = 'kupro-ai-usage.csv';
  a.click();
  URL.revokeObjectURL(url);
}
