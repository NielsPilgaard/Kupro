import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate, useSearch } from '@tanstack/react-router';
import { Fragment, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import {
  createBetaInvitesMutation,
  listOperatorActionsInfiniteOptions,
  listOperatorInvitesInfiniteOptions,
  listOperatorWaitlistInfiniteOptions,
  listOperatorWaitlistOptions,
  listOperatorWorkspacesInfiniteOptions,
  resendBetaInviteMutation,
  voidBetaInviteMutation,
} from '../../api/gen/@tanstack/react-query.gen';
import type {
  AiAgentUse,
  BetaInviteStatus,
  CurrentTool,
  ListOperatorWaitlistData,
  OperatorInvite,
  OperatorWaitlistRow,
  TeamSize,
  WaitlistStatus,
} from '../../api/gen/types.gen';
import { useIsOperator } from '../../auth/roles';
import { Dialog } from '../../components/Dialog';
import { useToast } from '../../components/Toasts';
import { Button } from '../../components/ui';
import { useDate, useDateTime } from '../../lib/format';
import type { OperatorView } from './views';


const statuses: WaitlistStatus[] = ['waiting', 'unconfirmed', 'invited', 'accepted'];
const teamSizes: TeamSize[] = ['one', 'twoToFive', 'sixToTwenty', 'twentyOnePlus'];
const tools: CurrentTool[] = ['jira', 'azureDevOps', 'linear', 'gitHubIssues', 'trello', 'other', 'none'];
const agentUses: AiAgentUse[] = ['yes', 'sometimes', 'no'];

const field = 'h-[var(--control)] min-w-0 rounded-r1 border border-line bg-panel px-2';
const th = 'sticky top-0 h-[var(--row)] bg-sunk px-2.5 text-left text-xs font-medium whitespace-nowrap text-mute';
const td = 'h-[var(--row)] border-t border-line px-2.5 whitespace-nowrap';

/** Paged with nextCursor, 50 rows at a time. */
const paging = {
  initialPageParam: '0',
  getNextPageParam: (last: { nextCursor?: string | null }) => last.nextCursor ?? undefined,
};

/**
 * `/operator` (task 040, prototype 01 Tables): Kupro's staff work the waitlist, send and manage beta invites, and see
 * every workspace's counts. Counts and metadata only; the API refuses anyone without the operator role.
 */
export function OperatorPage() {
  const { t } = useTranslation();
  const isOperator = useIsOperator();
  const { view = 'waitlist' } = useSearch({ strict: false }) as { view?: OperatorView };
  const navigate = useNavigate();
  const { data: counts } = useQuery(listOperatorWaitlistOptions({ query: { limit: 1 } }));

  if (!isOperator) {
    return (
      <main className="mx-auto flex max-w-md flex-1 flex-col justify-center gap-3 p-6">
        <h1 className="font-display text-2xl font-bold">{t('operator.title')}</h1>
        <p className="text-mute">{t('operator.notOperator')}</p>
        <Link to="/" className="self-start text-acc-ink underline">
          {t('beta.toKupro')}
        </Link>
      </main>
    );
  }

  const tab = (v: OperatorView, count?: number) => (
    <button
      key={v}
      type="button"
      aria-current={view === v}
      onClick={() => void navigate({ to: '/operator', search: { view: v } })}
      className="flex h-[var(--nav-item)] shrink-0 items-center gap-2 rounded-r1 px-2.5 text-left aria-[current=true]:bg-side-sel aria-[current=true]:font-semibold"
    >
      {t(`operator.nav.${v}`)}
      {count != null && count > 0 && <span className="ml-auto font-mono text-xs opacity-75">{count}</span>}
    </button>
  );

  return (
    <div className="grid min-h-screen grid-cols-1 md:grid-cols-[var(--sidebar)_minmax(0,1fr)]">
      <nav aria-label={t('operator.title')} className="flex gap-0.5 overflow-x-auto bg-side p-1.5 text-side-ink md:flex-col md:p-2">
        <div className="hidden px-2.5 pt-1.5 font-display text-md font-semibold md:block">{t('operator.title')}</div>
        <div className="hidden px-2.5 pb-3 font-mono text-xs opacity-70 md:block">{t('operator.role')}</div>
        {tab('waitlist', counts?.counts.waiting)}
        {tab('invites')}
        {tab('workspaces')}
        {tab('log')}
        <p className="mt-auto hidden p-2.5 text-xs opacity-70 md:block">{t('operator.metadataOnly')}</p>
        <Link to="/" className="hidden p-2.5 text-xs underline opacity-70 md:block">
          {t('beta.toKupro')}
        </Link>
      </nav>
      <main className="min-w-0 p-4 pb-20 md:px-6 md:pt-5">
        {view === 'waitlist' && <Waitlist />}
        {view === 'invites' && <Invites />}
        {view === 'workspaces' && <Workspaces />}
        {view === 'log' && <Log />}
      </main>
    </div>
  );
}

function Head({ title, sub, children }: { title: string; sub?: string; children?: ReactNode }) {
  return (
    <div className="mb-4 flex flex-wrap items-end gap-3">
      <div>
        <h1 className="font-display text-2xl font-semibold">{title}</h1>
        {sub && <p className="text-mute">{sub}</p>}
      </div>
      <span className="flex-1" />
      {children}
    </div>
  );
}

function Table({ head, children, empty }: { head: ReactNode; children: ReactNode; empty: boolean }) {
  const { t } = useTranslation();
  return (
    <div className="overflow-x-auto rounded-r2 border border-line bg-panel">
      <table className="w-full border-collapse">
        <thead>
          <tr>{head}</tr>
        </thead>
        <tbody>
          {children}
          {empty && (
            <tr>
              <td colSpan={99} className="p-10 text-center text-mute">
                {t('operator.empty')}
              </td>
            </tr>
          )}
        </tbody>
      </table>
    </div>
  );
}

function More({ query }: { query: { hasNextPage: boolean; isFetchingNextPage: boolean; fetchNextPage(): unknown } }) {
  const { t } = useTranslation();
  return query.hasNextPage ? (
    <Button className="mt-3" disabled={query.isFetchingNextPage} onClick={() => void query.fetchNextPage()}>
      {t('operator.more')}
    </Button>
  ) : null;
}

function Chip({ tone = 'mute', children }: { tone?: 'mute' | 'ok' | 'warn' | 'acc'; children: ReactNode }) {
  const tones = {
    mute: 'bg-sunk text-mute',
    ok: 'bg-ok/15 text-ok',
    warn: 'bg-warn/20 text-warn',
    acc: 'bg-sel text-acc-ink',
  };
  return <span className={`inline-flex items-center rounded-full px-2 text-xs whitespace-nowrap ${tones[tone]}`}>{children}</span>;
}

const statusTone: Record<WaitlistStatus, 'mute' | 'ok' | 'warn' | 'acc'> = { waiting: 'mute', unconfirmed: 'warn', invited: 'acc', accepted: 'ok' };
const inviteTone: Record<BetaInviteStatus, 'mute' | 'ok' | 'warn' | 'acc'> = {
  pending: 'acc',
  expired: 'warn',
  accepted: 'ok',
  used: 'ok',
  voided: 'mute',
};

function useRefresh() {
  const qc = useQueryClient();
  return () =>
    void qc.invalidateQueries({
      predicate: (q) => typeof q.queryKey[0] === 'object' && String((q.queryKey[0] as { _id?: string })._id).startsWith('listOperator'),
    });
}

function Waitlist() {
  const { t } = useTranslation();
  const date = useDate();
  const [q, setQ] = useState('');
  const [status, setStatus] = useState<WaitlistStatus | ''>('waiting');
  const [tool, setTool] = useState<CurrentTool | ''>('');
  const [team, setTeam] = useState<TeamSize | ''>('');
  const [agents, setAgents] = useState<AiAgentUse | ''>('');
  const [language, setLanguage] = useState<'' | 'en' | 'da'>('');
  const [open, setOpen] = useState<string | null>(null);
  const [selected, setSelected] = useState<Map<string, OperatorWaitlistRow>>(new Map());
  const [dialog, setDialog] = useState<'batch' | 'email' | null>(null);

  const query: ListOperatorWaitlistData['query'] = {
    ...(q.trim() ? { q: q.trim() } : {}),
    ...(status ? { status } : {}),
    ...(tool ? { currentTool: tool } : {}),
    ...(team ? { teamSize: team } : {}),
    ...(agents ? { aiAgents: agents } : {}),
    ...(language ? { language } : {}),
  };
  const list = useInfiniteQuery({ ...listOperatorWaitlistInfiniteOptions({ query }), ...paging });
  const rows = list.data?.pages.flatMap((p) => p.items) ?? [];
  const counts = list.data?.pages[0]?.counts;
  const selectable = rows.filter((r) => r.status === 'waiting' && r.entryId);
  const toggle = (row: OperatorWaitlistRow, on: boolean) =>
    setSelected((all) => {
      const next = new Map(all);
      if (on) next.set(row.entryId!, row);
      else next.delete(row.entryId!);
      return next;
    });

  const select = (label: string, value: string, onChange: (v: string) => void, options: [string, string][]) => (
    <select aria-label={label} value={value} onChange={(e) => onChange(e.target.value)} className={field}>
      {options.map(([v, l]) => (
        <option key={v} value={v}>
          {l}
        </option>
      ))}
    </select>
  );

  return (
    <section>
      <Head
        title={t('operator.nav.waitlist')}
        sub={counts ? t('operator.waitlistCounts', { waiting: counts.waiting, unconfirmed: counts.unconfirmed, invited: counts.invited, accepted: counts.accepted }) : undefined}
      >
        <Button onClick={() => setDialog('email')}>{t('operator.inviteEmail')}</Button>
      </Head>
      <div className="mb-3 flex flex-wrap items-center gap-2">
        <input type="search" value={q} onChange={(e) => setQ(e.target.value)} placeholder={t('operator.searchEmail')} aria-label={t('operator.searchEmail')} className={`${field} w-52`} />
        {select(t('operator.filter.status'), status, (v) => setStatus(v as WaitlistStatus | ''), [
          ...statuses.map((s) => [s, t(`operator.status.${s}`)] as [string, string]),
          ['', t('operator.filter.all')],
        ])}
        {select(t('operator.filter.tool'), tool, (v) => setTool(v as CurrentTool | ''), [
          ['', t('operator.filter.anyTool')],
          ...tools.map((x) => [x, t(`operator.tool.${x}`)] as [string, string]),
        ])}
        {select(t('operator.filter.team'), team, (v) => setTeam(v as TeamSize | ''), [
          ['', t('operator.filter.anyTeam')],
          ...teamSizes.map((x) => [x, t(`operator.team.${x}`)] as [string, string]),
        ])}
        {select(t('operator.filter.agents'), agents, (v) => setAgents(v as AiAgentUse | ''), [
          ['', t('operator.filter.anyAgents')],
          ...agentUses.map((x) => [x, t(`operator.agents.${x}`)] as [string, string]),
        ])}
        {select(t('operator.filter.language'), language, (v) => setLanguage(v as '' | 'en' | 'da'), [
          ['', t('operator.filter.anyLanguage')],
          ['da', t('operator.language.da')],
          ['en', t('operator.language.en')],
        ])}
        <span className="flex-1" />
        <span className="text-xs text-mute">{t('operator.oldestFirst')}</span>
      </div>
      <Table
        empty={list.isSuccess && rows.length === 0}
        head={
          <>
            <th className={`${th} w-9`}>
              <input
                type="checkbox"
                aria-label={t('operator.selectAll')}
                checked={selectable.length > 0 && selectable.every((r) => selected.has(r.entryId!))}
                onChange={(e) => selectable.forEach((r) => toggle(r, e.target.checked))}
                className="accent-acc"
              />
            </th>
            <th className={th}>{t('operator.col.email')}</th>
            <th className={th}>{t('operator.col.language')}</th>
            <th className={th}>{t('operator.col.team')}</th>
            <th className={th}>{t('operator.col.tool')}</th>
            <th className={th}>{t('operator.col.agents')}</th>
            <th className={th}>{t('operator.col.why')}</th>
            <th className={th}>{t('operator.col.joined')}</th>
            <th className={th}>{t('operator.col.status')}</th>
          </>
        }
      >
        {rows.map((r) => {
          const id = r.entryId ?? r.inviteId ?? r.email;
          const isOpen = open === id;
          const can = r.status === 'waiting' && !!r.entryId;
          return (
            <Fragment key={id}>
            <tr
              tabIndex={0}
              data-testid="waitlist-row"
              aria-expanded={isOpen}
              onClick={(e) => (e.target as HTMLElement).tagName !== 'INPUT' && setOpen(isOpen ? null : id)}
              onKeyDown={(e) => {
                if (e.target === e.currentTarget && (e.key === 'Enter' || e.key === ' ')) {
                  e.preventDefault();
                  setOpen(isOpen ? null : id);
                }
              }}
              className={`cursor-pointer hover:bg-sel/50 ${r.entryId && selected.has(r.entryId) ? 'bg-sel' : ''}`}
            >
              <td className={td}>
                <input
                  type="checkbox"
                  disabled={!can}
                  checked={!!r.entryId && selected.has(r.entryId)}
                  onChange={(e) => toggle(r, e.target.checked)}
                  aria-label={t('operator.select', { email: r.email })}
                  className="accent-acc"
                />
              </td>
              <td className={td}>{r.email}</td>
              <td className={`${td} font-mono`}>{r.language}</td>
              <td className={td}>{r.teamSize ? t(`operator.team.${r.teamSize}`) : ''}</td>
              <td className={td}>{r.currentTool ? t(`operator.tool.${r.currentTool}`) : ''}</td>
              <td className={td}>{r.aiAgents ? t(`operator.agents.${r.aiAgents}`) : ''}</td>
              <td className={`${td} max-w-80 overflow-hidden text-ellipsis text-mute`}>{r.switchReason || '–'}</td>
              <td className={td}>{date(r.joinedAt)}</td>
              <td className={td}>
                <Chip tone={statusTone[r.status]}>{t(`operator.status.${r.status}`)}</Chip>
              </td>
            </tr>
            {isOpen && (
              <tr>
                <td colSpan={9} className="border-t border-line bg-sunk py-2.5 pr-2.5 pl-11">
                  {r.switchReason ? <q>{r.switchReason}</q> : <span className="text-mute">{t('operator.noWhy')}</span>}
                  <div className="mt-1.5 text-xs text-mute">
                    {t(r.status === 'unconfirmed' ? 'operator.detailUnconfirmed' : r.status === 'accepted' ? 'operator.detailAccepted' : 'operator.detail', {
                      joined: date(r.joinedAt),
                      confirmed: date(r.confirmedAt),
                      accepted: date(r.acceptedAt),
                      language: t(`operator.language.${r.language === 'da' ? 'da' : 'en'}`),
                    })}
                  </div>
                </td>
              </tr>
            )}
            </Fragment>
          );
        })}
      </Table>
      <More query={list} />
      <p className="mt-2 text-xs text-mute">{t('operator.retention')}</p>

      {selected.size > 0 && (
        <div className="fixed bottom-5 left-1/2 z-30 flex -translate-x-1/2 items-center gap-3 rounded-r2 bg-side py-2 pr-2 pl-4 text-side-ink shadow-float">
          <span>{t('operator.selected', { count: selected.size })}</span>
          <Button variant="primary" onClick={() => setDialog('batch')}>
            {t('operator.invite')}
          </Button>
          <Button variant="ghost" className="text-side-ink" onClick={() => setSelected(new Map())}>
            {t('operator.clear')}
          </Button>
        </div>
      )}
      {dialog === 'batch' && <BatchDialog rows={[...selected.values()]} onClose={() => setDialog(null)} onSent={() => setSelected(new Map())} />}
      {dialog === 'email' && <EmailDialog onClose={() => setDialog(null)} />}
    </section>
  );
}

function BatchDialog({ rows, onClose, onSent }: { rows: OperatorWaitlistRow[]; onClose(): void; onSent(): void }) {
  const { t } = useTranslation();
  const toast = useToast();
  const refresh = useRefresh();
  const [note, setNote] = useState('');
  const danish = rows.filter((r) => r.language === 'da').length;
  const send = useMutation({
    ...createBetaInvitesMutation(),
    onSuccess: (result) => {
      refresh();
      onSent();
      onClose();
      toast.info(t('operator.sent', { count: result.sent.length }) + (result.skipped > 0 ? ' ' + t('operator.skipped', { count: result.skipped }) : ''));
    },
  });

  return (
    <Dialog label={t('operator.inviteCount', { count: rows.length })} focusKey="batch" onClose={onClose}>
      <h2 className="font-display text-md font-semibold">{t('operator.inviteCount', { count: rows.length })}</h2>
      <p className="text-mute">{t('operator.languages', { da: danish, en: rows.length - danish })}</p>
      <MailPreview />
      <label className="flex flex-col gap-1">
        <span className="text-xs text-mute">{t('operator.note')}</span>
        <textarea data-autofocus rows={2} value={note} maxLength={500} onChange={(e) => setNote(e.target.value)} placeholder={t('operator.notePlaceholder')} className="rounded-r1 border border-line bg-panel px-2 py-1.5" />
      </label>
      {send.isError && <p className="text-sm text-bad">{t('operator.failed')}</p>}
      <div className="flex justify-end gap-2">
        <Button onClick={onClose}>{t('operator.cancel')}</Button>
        <Button
          variant="primary"
          disabled={send.isPending}
          onClick={() => send.mutate({ body: { entryIds: rows.map((r) => r.entryId!), ...(note.trim() ? { note: note.trim() } : {}) } })}
        >
          {t('operator.sendInvites')}
        </Button>
      </div>
    </Dialog>
  );
}

function EmailDialog({ onClose }: { onClose(): void }) {
  const { t } = useTranslation();
  const toast = useToast();
  const refresh = useRefresh();
  const [email, setEmail] = useState('');
  const [language, setLanguage] = useState<'da' | 'en'>('da');
  const [note, setNote] = useState('');
  const send = useMutation({
    ...createBetaInvitesMutation(),
    onSuccess: () => {
      refresh();
      onClose();
      toast.info(t('operator.sentTo', { email: email.trim() }));
    },
  });
  const code = (send.error as { code?: string } | null)?.code;

  return (
    <Dialog label={t('operator.inviteEmailTitle')} focusKey="email" onClose={onClose}>
      <form
        className="flex flex-col gap-3"
        onSubmit={(e) => {
          e.preventDefault();
          if (/^\S+@\S+\.\S+$/.test(email.trim())) send.mutate({ body: { email: email.trim(), language, ...(note.trim() ? { note: note.trim() } : {}) } });
        }}
      >
        <h2 className="font-display text-md font-semibold">{t('operator.inviteEmailTitle')}</h2>
        <p className="text-mute">{t('operator.inviteEmailLede')}</p>
        <label className="flex flex-col gap-1">
          <span className="text-xs text-mute">{t('operator.col.email')}</span>
          <input data-autofocus type="email" required value={email} onChange={(e) => setEmail(e.target.value)} placeholder={t('operator.emailPlaceholder')} className={field} />
        </label>
        <label className="flex flex-col gap-1">
          <span className="text-xs text-mute">{t('operator.col.language')}</span>
          <select value={language} onChange={(e) => setLanguage(e.target.value as 'da' | 'en')} className={field}>
            <option value="da">{t('operator.language.da')}</option>
            <option value="en">{t('operator.language.en')}</option>
          </select>
        </label>
        <label className="flex flex-col gap-1">
          <span className="text-xs text-mute">{t('operator.noteOptional')}</span>
          <input value={note} maxLength={500} onChange={(e) => setNote(e.target.value)} placeholder={t('operator.emailNotePlaceholder')} className={field} />
        </label>
        {send.isError && <p className="text-sm text-bad">{t(code === 'already_invited' ? 'operator.alreadyInvited' : 'operator.failed')}</p>}
        <div className="flex justify-end gap-2">
          <Button onClick={onClose}>{t('operator.cancel')}</Button>
          <Button variant="primary" type="submit" disabled={send.isPending}>
            {t('operator.sendInvite')}
          </Button>
        </div>
      </form>
    </Dialog>
  );
}

function MailPreview() {
  const { t } = useTranslation();
  return (
    <div className="flex flex-col gap-1 rounded-r1 bg-sunk px-3 py-2.5 text-sm">
      <span>
        <b>{t('operator.mailSubjectLabel')}</b> {t('operator.mailSubject')}
      </span>
      <span className="text-mute">{t('operator.mailBody')}</span>
    </div>
  );
}

function Invites() {
  const { t } = useTranslation();
  const date = useDate();
  const toast = useToast();
  const refresh = useRefresh();
  const list = useInfiniteQuery({ ...listOperatorInvitesInfiniteOptions(), ...paging });
  const rows = list.data?.pages.flatMap((p) => p.items) ?? [];
  const resend = useMutation({
    ...resendBetaInviteMutation(),
    onSuccess: (invite) => {
      refresh();
      toast.info(t('operator.resent', { email: invite.email }));
    },
    onError: () => toast.error(t('operator.failed')),
  });
  const voidInvite = useMutation({
    ...voidBetaInviteMutation(),
    onSuccess: () => {
      refresh();
      toast.info(t('operator.voided'));
    },
    onError: () => toast.error(t('operator.failed')),
  });
  const canResend = (i: OperatorInvite) => i.status === 'pending' || i.status === 'expired';
  const canVoid = (i: OperatorInvite) => i.status !== 'used' && i.status !== 'voided';

  return (
    <section>
      <Head title={t('operator.nav.invites')} sub={t('operator.invitesLede')} />
      <Table
        empty={list.isSuccess && rows.length === 0}
        head={
          <>
            {(['email', 'sent', 'by', 'expires', 'note', 'status'] as const).map((c) => (
              <th key={c} className={th}>
                {t(`operator.col.${c}`)}
              </th>
            ))}
            <th className={th}>
              <span className="sr-only">{t('operator.col.actions')}</span>
            </th>
          </>
        }
      >
        {rows.map((i) => (
          <tr key={i.id} data-testid="invite-row">
            <td className={td}>{i.email}</td>
            <td className={td}>{date(i.sentAt)}</td>
            <td className={td}>{i.invitedBy}</td>
            <td className={td}>{i.status === 'pending' || i.status === 'expired' ? date(i.expiresAt) : ''}</td>
            <td className={`${td} text-mute`}>{i.note}</td>
            <td className={td}>
              <Chip tone={inviteTone[i.status]}>{t(`operator.inviteStatus.${i.status}`)}</Chip>
              {i.workspaceSlug && <span className="ml-2 font-mono text-xs text-mute">{i.workspaceSlug}</span>}
            </td>
            <td className={`${td} text-right`}>
              {canResend(i) && (
                <Button variant="ghost" className="text-acc-ink" disabled={resend.isPending} onClick={() => resend.mutate({ path: { id: i.id } })}>
                  {t('operator.resend')}
                </Button>
              )}
              {canVoid(i) && (
                <Button variant="ghost" className="text-bad" disabled={voidInvite.isPending} onClick={() => voidInvite.mutate({ path: { id: i.id } })}>
                  {t('operator.void')}
                </Button>
              )}
            </td>
          </tr>
        ))}
      </Table>
      <More query={list} />
    </section>
  );
}

function Workspaces() {
  const { t, i18n } = useTranslation();
  const date = useDate();
  const [q, setQ] = useState('');
  const list = useInfiniteQuery({ ...listOperatorWorkspacesInfiniteOptions({ query: q.trim() ? { q: q.trim() } : {} }), ...paging });
  const rows = list.data?.pages.flatMap((p) => p.items) ?? [];
  const euro = new Intl.NumberFormat(i18n.language, { style: 'currency', currency: 'EUR' });

  return (
    <section>
      <Head title={t('operator.nav.workspaces')} sub={t('operator.workspacesLede')}>
        <input type="search" value={q} onChange={(e) => setQ(e.target.value)} placeholder={t('operator.searchWorkspace')} aria-label={t('operator.searchWorkspace')} className={`${field} w-56`} />
      </Head>
      <Table
        empty={list.isSuccess && rows.length === 0}
        head={
          <>
            <th className={th}>{t('operator.col.workspace')}</th>
            <th className={th}>{t('operator.col.owner')}</th>
            <th className={`${th} text-right`}>{t('operator.col.seats')}</th>
            <th className={`${th} text-right`}>{t('operator.col.guests')}</th>
            <th className={`${th} text-right`}>{t('operator.col.agentCount')}</th>
            <th className={th}>{t('operator.col.betaSince')}</th>
            <th className={`${th} text-right`}>{t('operator.col.ai')}</th>
            <th className={th}>{t('operator.col.lastActivity')}</th>
          </>
        }
      >
        {rows.map((w) => (
          <tr key={w.id} data-testid="workspace-row">
            <td className={td}>
              <b>{w.name}</b> <span className="font-mono text-mute">{w.slug}</span>
            </td>
            <td className={td}>{w.owners.join(', ')}</td>
            <td className={`${td} text-right tabular-nums`}>{w.seats}</td>
            <td className={`${td} text-right tabular-nums`}>{w.guests}</td>
            <td className={`${td} text-right tabular-nums`}>{w.agentLimit == null ? w.agents : t('operator.ofLimit', { count: w.agents, limit: w.agentLimit })}</td>
            <td className={td}>{w.betaSince ? date(w.betaSince) : t('operator.beforeBeta')}</td>
            <td className={`${td} text-right tabular-nums`}>{w.ownAiKey ? <Chip>{t('operator.ownKey')}</Chip> : euro.format(w.aiSpendEuro)}</td>
            <td className={`${td} text-mute`}>{w.lastActivity ? date(w.lastActivity) : ''}</td>
          </tr>
        ))}
      </Table>
      <More query={list} />
    </section>
  );
}

function Log() {
  const { t } = useTranslation();
  const time = useDateTime();
  const list = useInfiniteQuery({ ...listOperatorActionsInfiniteOptions(), ...paging });
  const rows = list.data?.pages.flatMap((p) => p.items) ?? [];

  return (
    <section>
      <Head title={t('operator.nav.log')} sub={t('operator.logLede')} />
      <Table
        empty={list.isSuccess && rows.length === 0}
        head={(['when', 'who', 'what', 'note'] as const).map((c) => (
          <th key={c} className={th}>
            {t(`operator.col.${c}`)}
          </th>
        ))}
      >
        {rows.map((a) => (
          <tr key={a.id}>
            <td className={`${td} font-mono`}>{time(a.at)}</td>
            <td className={td}>{a.operator}</td>
            <td className={td}>{t(`operator.kind.${a.kind}`, { email: a.email ?? a.workspaceSlug ?? t('operator.removedAddress') })}</td>
            <td className={`${td} text-mute`}>{a.note}</td>
          </tr>
        ))}
      </Table>
      <More query={list} />
    </section>
  );
}
