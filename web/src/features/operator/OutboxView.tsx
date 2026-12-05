import { useInfiniteQuery, useMutation } from '@tanstack/react-query';
import type { TFunction } from 'i18next';
import { Fragment, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { listOperatorOutboxInfiniteOptions } from '../../api/gen/@tanstack/react-query.gen';
import { deleteOutboxMessages, retryOutboxMessages } from '../../api/gen/sdk.gen';
import type { OutboxDeadMessage, OutboxDeleted, OutboxFailure, OutboxRetried } from '../../api/gen/types.gen';
import { Dialog } from '../../components/Dialog';
import { useToast } from '../../components/Toasts';
import { Button } from '../../components/ui';
import { useDate, useDateTime, useRelativeTime } from '../../lib/format';
import { paging, useRefresh } from './lists';
import { Chip, field, Head, More, Table, td, th } from './parts';

const failures: OutboxFailure[] = ['unavailable', 'rejected', 'unreadable', 'other'];
/** The API takes at most this many ids a call; a bigger selection goes in batches. */
const maxBatch = 100;
const batches = (ids: string[]) => Array.from({ length: Math.ceil(ids.length / maxBatch) }, (_, i) => ids.slice(i * maxBatch, (i + 1) * maxBatch));

async function retryAll(ids: string[]): Promise<OutboxRetried> {
  const all: OutboxRetried = { items: [], skipped: 0 };
  for (const batch of batches(ids)) {
    const { data } = await retryOutboxMessages({ body: { ids: batch }, throwOnError: true });
    all.items.push(...data.items);
    all.skipped += data.skipped;
  }
  return all;
}

async function deleteAll(ids: string[]): Promise<OutboxDeleted> {
  const all: OutboxDeleted = { deleted: 0, skipped: 0 };
  for (const batch of batches(ids)) {
    const { data } = await deleteOutboxMessages({ body: { ids: batch }, throwOnError: true });
    all.deleted += data.deleted;
    all.skipped += data.skipped;
  }
  return all;
}

const failureTone: Record<OutboxFailure, 'warn' | 'bad' | 'mute'> = { unavailable: 'warn', rejected: 'bad', unreadable: 'bad', other: 'mute' };

/**
 * Outbox (task 044, prototype 01 Table): emails Kupro gave up on after a day of retries. Retry sends now and says what
 * happened; delete means never sent. Metadata only, never the email itself (ADR-025).
 */
export function Outbox() {
  const { t } = useTranslation();
  const toast = useToast();
  const refresh = useRefresh();
  const date = useDate();
  const dateTime = useDateTime();
  const ago = useRelativeTime();
  const [failure, setFailure] = useState<OutboxFailure | ''>('');
  const [open, setOpen] = useState<string | null>(null);
  const [selected, setSelected] = useState<Set<string>>(new Set());
  const [deleting, setDeleting] = useState<OutboxDeadMessage[] | null>(null);

  const list = useInfiniteQuery({ ...listOperatorOutboxInfiniteOptions({ query: failure ? { failure } : {} }), ...paging });
  const rows = list.data?.pages.flatMap((p) => p.items) ?? [];
  const first = list.data?.pages[0];
  const shown = selected.size > 0 ? rows.filter((r) => selected.has(r.id)) : [];
  const toggle = (id: string, on: boolean) =>
    setSelected((all) => {
      const next = new Set(all);
      if (on) next.add(id);
      else next.delete(id);
      return next;
    });

  const retry = useMutation({
    mutationFn: retryAll,
    onSuccess: (result) => {
      setSelected(new Set());
      toast.info(retriedText(t, result));
      return refresh();
    },
    // A later batch can fail after earlier ones went through: refresh, so the list shows what is left.
    onError: () => {
      toast.error(t('operator.failed'));
      return refresh();
    },
  });
  const retryIds = (ids: string[]) => retry.mutate(ids);

  return (
    <section>
      <Head
        title={t('operator.nav.outbox')}
        sub={first ? t('operator.outbox.lede', { count: first.total, retrying: first.retrying }) : undefined}
      />
      <div className="mb-3 flex flex-wrap items-center gap-2">
        <select
          aria-label={t('operator.outbox.why')}
          value={failure}
          onChange={(e) => {
            setFailure(e.target.value as OutboxFailure | '');
            setSelected(new Set());
          }}
          className={field}
        >
          <option value="">{t('operator.outbox.anyReason')}</option>
          {failures.map((f) => (
            <option key={f} value={f}>
              {t(`operator.outbox.failure.${f}`)}
            </option>
          ))}
        </select>
        <span className="flex-1" />
        <span className="text-xs text-mute">{t('operator.outbox.newestFirst')}</span>
      </div>
      <Table
        empty={false}
        head={
          <>
            <th className={`${th} w-9`}>
              <input
                type="checkbox"
                aria-label={t('operator.selectAll')}
                checked={rows.length > 0 && rows.every((r) => selected.has(r.id))}
                onChange={(e) => rows.forEach((r) => toggle(r.id, e.target.checked))}
                className="accent-acc"
              />
            </th>
            <th className={th}>{t('operator.outbox.to')}</th>
            <th className={th}>{t('operator.outbox.what')}</th>
            <th className={th}>{t('operator.outbox.why')}</th>
            <th className={th}>{t('operator.outbox.gaveUp')}</th>
            <th className={`${th} text-right`}>{t('operator.outbox.deleted')}</th>
            <th className={th} />
          </>
        }
      >
        {rows.map((m) => {
          const isOpen = open === m.id;
          return (
            <Fragment key={m.id}>
              <tr
                tabIndex={0}
                data-testid="outbox-row"
                aria-expanded={isOpen}
                onClick={(e) => !(e.target as HTMLElement).closest('input, button') && setOpen(isOpen ? null : m.id)}
                onKeyDown={(e) => {
                  if (e.target === e.currentTarget && (e.key === 'Enter' || e.key === ' ')) {
                    e.preventDefault();
                    setOpen(isOpen ? null : m.id);
                  }
                }}
                className={`cursor-pointer hover:bg-sel/50 ${selected.has(m.id) ? 'bg-sel' : ''}`}
              >
                <td className={td}>
                  <input
                    type="checkbox"
                    checked={selected.has(m.id)}
                    onChange={(e) => toggle(m.id, e.target.checked)}
                    aria-label={t('operator.select', { email: m.target })}
                    className="accent-acc"
                  />
                </td>
                <td className={td}>{m.target}</td>
                <td className={`${td} max-w-72 overflow-hidden text-ellipsis`} title={m.summary}>
                  <Chip>{t(`operator.outbox.kind.${m.kind}`, { defaultValue: m.kind })}</Chip> {m.summary}
                </td>
                <td className={td}>
                  <Chip tone={failureTone[m.failure]}>{t(`operator.outbox.failure.${m.failure}`)}</Chip>
                </td>
                <td className={td}>
                  {ago(m.deadAt)} <span className="text-xs text-mute">· {t('operator.outbox.tries', { count: m.attempts })}</span>
                </td>
                <td className={`${td} text-right`}>{date(m.deletesAt)}</td>
                <td className={td}>
                  <div className="flex justify-end gap-1">
                    <Button disabled={retry.isPending} onClick={() => retryIds([m.id])}>
                      {t('operator.outbox.retry')}
                    </Button>
                    <Button variant="ghost" className="text-bad" onClick={() => setDeleting([m])}>
                      {t('operator.outbox.delete')}
                    </Button>
                  </div>
                </td>
              </tr>
              {isOpen && (
                <tr>
                  <td colSpan={7} className="border-t border-line bg-sunk py-2.5 pr-2.5 pl-11">
                    <div className="grid gap-2">
                      <pre className="rounded-r1 bg-panel px-2.5 py-2 font-mono text-xs whitespace-pre-wrap">{m.error ?? '–'}</pre>
                      <span className="text-mute">{t(`operator.outbox.advice.${m.failure}`)}</span>
                      <span className="text-xs text-mute">
                        {t('operator.outbox.detail', { written: dateTime(m.createdAt), gaveUp: dateTime(m.deadAt), count: m.attempts })}
                      </span>
                    </div>
                  </td>
                </tr>
              )}
            </Fragment>
          );
        })}
        {list.isError && rows.length === 0 && (
          <tr>
            <td colSpan={7} className="p-10 text-center text-mute">
              {t('operator.outbox.loadFailed')}{' '}
              <Button variant="ghost" onClick={() => void list.refetch()}>
                {t('common.retry')}
              </Button>
            </td>
          </tr>
        )}
        {list.isSuccess && rows.length === 0 && (
          <tr>
            <td colSpan={7} className="p-10 text-center text-mute">
              {t(failure ? 'operator.empty' : 'operator.outbox.none')}
            </td>
          </tr>
        )}
      </Table>
      <More query={list} />
      <p className="mt-2 text-xs text-mute">{t('operator.outbox.retention')}</p>

      {shown.length > 0 && (
        <div className="fixed bottom-5 left-1/2 z-30 flex -translate-x-1/2 items-center gap-3 rounded-r2 bg-side py-2 pr-2 pl-4 text-side-ink shadow-float">
          <span>{t('operator.selected', { count: shown.length })}</span>
          <Button variant="primary" disabled={retry.isPending} onClick={() => retryIds(shown.map((m) => m.id))}>
            {t('operator.outbox.retryCount', { count: shown.length })}
          </Button>
          <Button onClick={() => setDeleting(shown)}>{t('operator.outbox.deleteCount', { count: shown.length })}</Button>
          <Button variant="ghost" className="text-side-ink" onClick={() => setSelected(new Set())}>
            {t('operator.clear')}
          </Button>
        </div>
      )}
      {deleting && (
        <DeleteDialog
          rows={deleting}
          onClose={() => setDeleting(null)}
          onDeleted={() => setSelected((all) => new Set([...all].filter((id) => !deleting.some((m) => m.id === id))))}
        />
      )}
    </section>
  );
}

function retriedText(t: TFunction, result: OutboxRetried) {
  const failed = result.items.filter((i) => !i.sent);
  const sent = result.items.length - failed.length;
  const parts = [t('operator.outbox.sent', { count: sent })];
  const reasons = new Set(failed.map((i) => i.failure ?? 'other'));
  if (reasons.size === 1) parts.push(t('operator.outbox.failedAgain', { count: failed.length, why: t(`operator.outbox.failure.${[...reasons][0]!}`) }));
  else if (reasons.size > 1) parts.push(t('operator.outbox.failedAgainMixed', { count: failed.length }));
  if (result.skipped > 0) parts.push(t('operator.outbox.skipped', { count: result.skipped }));
  return parts.join(' ');
}

function DeleteDialog({ rows, onClose, onDeleted }: { rows: OutboxDeadMessage[]; onClose(): void; onDeleted(): void }) {
  const { t } = useTranslation();
  const toast = useToast();
  const refresh = useRefresh();
  const remove = useMutation({
    mutationFn: deleteAll,
    onSuccess: (result) => {
      onDeleted();
      onClose();
      toast.info(t('operator.outbox.deletedCount', { count: result.deleted }) + (result.skipped > 0 ? ' ' + t('operator.outbox.skipped', { count: result.skipped }) : ''));
      return refresh();
    },
    // A later batch can fail after earlier ones went through: refresh, so the list shows what is left.
    onError: () => refresh(),
  });
  const title = t('operator.outbox.deleteTitle', { count: rows.length });

  return (
    <Dialog label={title} focusKey="outbox-delete" onClose={onClose}>
      <h2 className="font-display text-md font-semibold">{title}</h2>
      <ul className="list-disc pl-5">
        {rows.map((m) => (
          <li key={m.id}>{t('operator.outbox.deleteItem', { kind: t(`operator.outbox.kind.${m.kind}`, { defaultValue: m.kind }), to: m.target })}</li>
        ))}
      </ul>
      <p className="text-mute">{t('operator.outbox.deleteBody')}</p>
      {remove.isError && <p className="text-sm text-bad">{t('operator.failed')}</p>}
      <div className="flex justify-end gap-2">
        <Button onClick={onClose}>{t('operator.cancel')}</Button>
        <Button variant="primary" data-autofocus disabled={remove.isPending} onClick={() => remove.mutate(rows.map((m) => m.id))}>
          {t('operator.outbox.delete')}
        </Button>
      </div>
    </Dialog>
  );
}
