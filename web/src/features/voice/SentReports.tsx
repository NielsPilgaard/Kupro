import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import type { TFunction } from 'i18next';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import {
  deleteMyVoiceReportMutation,
  getMyVoiceReportOptions,
  listMyVoiceReportsInfiniteOptions,
  listMyVoiceReportsInfiniteQueryKey,
} from '../../api/gen/@tanstack/react-query.gen';
import type { MyVoiceReport, VoiceReportContent, VoiceReportReading } from '../../api/gen/types.gen';
import { Button } from '../../components/ui';
import { useDate, useDateTime } from '../../lib/format';
import { StoredRecording } from './VoiceReport';

const paging = {
  initialPageParam: '0',
  getNextPageParam: (last: { nextCursor?: string | null }) => last.nextCursor ?? undefined,
};

/** What Kupro understood, as stored: no titles, names or values (task 059 D9). */
// eslint-disable-next-line react-refresh/only-export-components
export function describeReading(t: TFunction, reading: VoiceReportReading | null): string {
  if (!reading || reading.kind === 'none') return t('voiceReport.understood.none');
  if (reading.kind === 'navigate') return t('voiceReport.understood.navigate', { view: reading.view ?? '' });
  return (reading.operations ?? [])
    .map((o) => `${t(`meeting.op.${o.operation}`)} ${o.issue ?? ''} (${Math.round(o.confidence * 100)} %)`.replace('  ', ' '))
    .join(', ');
}

/** The rest of what was sent: page, browser and app. */
// eslint-disable-next-line react-refresh/only-export-components
export const contextLine = (c: VoiceReportContent) =>
  [c.route, [c.browser, c.os].filter(Boolean).join(', '), c.appVersion, c.latencyMs != null ? `${c.latencyMs} ms` : null].filter(Boolean).join(' · ');

/**
 * Settings → Voice → "Recordings you sent" (task 059, prototype 04): what the person sent, when each goes, play and
 * delete. Deleting withdraws the consent. Shown where reports can be sent (`offered`), and wherever the person has some.
 */
export function SentReports({ offered }: { offered: boolean }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const [message, setMessage] = useState('');
  const list = useInfiniteQuery({ ...listMyVoiceReportsInfiniteOptions(), ...paging });
  const rows = list.data?.pages.flatMap((p) => p.items) ?? [];
  if (!list.data || (!offered && rows.length === 0)) return null;

  return (
    <section className="flex flex-col gap-3" data-testid="voice-reports-mine">
      <div>
        <h2 className="text-lg font-semibold">{t('voiceReport.mine.title')}</h2>
        <p className="text-sm text-mute">{t('voiceReport.mine.lede')}</p>
      </div>
      {rows.length === 0 ? (
        <p className="text-mute">{t('voiceReport.mine.empty')}</p>
      ) : (
        <ul className="flex flex-col rounded-r2 border border-line bg-panel">
          {rows.map((r) => (
            <Row
              key={r.id}
              report={r}
              onDeleted={() => {
                setMessage(t('voiceReport.mine.deleted'));
                return qc.invalidateQueries({ queryKey: listMyVoiceReportsInfiniteQueryKey() });
              }}
            />
          ))}
        </ul>
      )}
      {list.hasNextPage && (
        <Button className="self-start" disabled={list.isFetchingNextPage} onClick={() => void list.fetchNextPage()}>
          {t('operator.more')}
        </Button>
      )}
      <p role="status" className="text-sm">
        {message}
      </p>
    </section>
  );
}

function Row({ report: r, onDeleted }: { report: MyVoiceReport; onDeleted(): Promise<unknown> }) {
  const { t, i18n } = useTranslation();
  const date = useDate();
  const dateTime = useDateTime();
  const [open, setOpen] = useState(false);
  const [asking, setAsking] = useState(false);
  const detail = useQuery({ ...getMyVoiceReportOptions({ path: { id: r.id } }), enabled: open });
  const remove = useMutation({ ...deleteMyVoiceReportMutation(), onSuccess: onDeleted });
  const closed = r.status === 'closed';
  const seconds = r.audioSeconds != null ? t('voiceReport.seconds', { seconds: r.audioSeconds.toLocaleString(i18n.language, { maximumFractionDigits: 1 }) }) : t('voiceReport.textOnly');
  const meta = [dateTime(r.sentAt), r.workspace, !closed && seconds, t(`voiceReport.mine.status.${r.status}`), !closed && t('voiceReport.mine.deletesBy', { date: date(r.deletesBy) })]
    .filter(Boolean)
    .join(' · ');
  const content = detail.data?.content;

  return (
    <li className="flex flex-col gap-2.5 border-t border-line p-3 first:border-t-0 sm:px-4" data-testid="voice-report-mine">
      <div className="flex flex-wrap items-center gap-2">
        <div className="min-w-0 flex-1">
          <div className="font-semibold">{t(`voiceReport.trigger.${r.trigger}`)}</div>
          <div data-sensitive className="text-sm text-mute">{meta}</div>
        </div>
        {!closed && (
          <div className="flex gap-2 max-sm:w-full max-sm:[&>button]:h-11 max-sm:[&>button]:flex-1 max-sm:[&>button]:justify-center">
            <Button aria-expanded={open} onClick={() => setOpen((o) => !o)}>
              {t(open ? 'voiceReport.mine.hide' : 'voiceReport.mine.show')}
            </Button>
            <Button onClick={() => setAsking(true)}>{t('voiceReport.mine.delete')}</Button>
          </div>
        )}
      </div>
      {asking && (
        <div role="alertdialog" aria-label={t('voiceReport.mine.delete')} className="flex flex-wrap items-center gap-2 rounded-r2 bg-sunk p-3">
          <span className="min-w-0 flex-1">{t('voiceReport.mine.confirm')}</span>
          <Button autoFocus disabled={remove.isPending} className="text-bad!" onClick={() => remove.mutate({ path: { id: r.id } })}>
            {t('voiceReport.mine.delete')}
          </Button>
          <Button onClick={() => setAsking(false)}>{t('voiceReport.mine.keep')}</Button>
          {remove.isError && (
            <span role="alert" className="w-full text-sm text-bad">
              {t('voiceReport.mine.deleteFailed')}
            </span>
          )}
        </div>
      )}
      {open && content && (
        <div className="flex flex-col gap-2 rounded-r2 bg-sunk p-3 text-sm">
          {r.audioSeconds != null && <StoredRecording id={r.id} operator={false} seconds={r.audioSeconds} />}
          <ReportText content={content} heard={t('voiceReport.mine.heard')} understood={t('voiceReport.mine.understood')} note={t('voiceReport.mine.note')} />
          <p className="text-mute">
            <b>{t('voiceReport.mine.also')}</b> {[contextLine(content), t(`voiceReport.language.${r.language === 'da' ? 'da' : 'en'}`)].filter(Boolean).join(' · ')}
          </p>
        </div>
      )}
    </li>
  );
}

/** Heard, understood and the note, as stored. */
export function ReportText({ content, heard, understood, note }: { content: VoiceReportContent; heard: string; understood: string; note: string }) {
  const { t } = useTranslation();
  return (
    <>
      {content.transcript && (
        <p data-sensitive>
          <b>{heard}</b> “{content.transcript}”
        </p>
      )}
      <p data-sensitive>
        <b>{understood}</b> {describeReading(t, content.reading)}
      </p>
      {content.note && (
        <p data-sensitive>
          <b>{note}</b> {content.note}
        </p>
      )}
    </>
  );
}
