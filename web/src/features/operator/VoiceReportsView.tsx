import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import {
  deleteOperatorVoiceReportMutation,
  getOperatorVoiceReportOptions,
  getOperatorVoiceReportQueryKey,
  getOperatorVoiceReportSummaryOptions,
  listOperatorVoiceReportsInfiniteOptions,
  updateOperatorVoiceReportMutation,
} from '../../api/gen/@tanstack/react-query.gen';
import type { OperatorVoiceReport, OperatorVoiceReportDetail, VoiceReportStatus, VoiceReportTrigger } from '../../api/gen/types.gen';
import { useToast } from '../../components/Toasts';
import { Button } from '../../components/ui';
import { useDate } from '../../lib/format';
import { contextLine, ReportText } from '../voice/SentReports';
import { StoredRecording } from '../voice/VoiceReport';
import { paging } from './lists';
import { Chip, field, Head, More, Table, td, th } from './parts';

const statuses: VoiceReportStatus[] = ['new', 'fixing', 'closed'];
const triggers: VoiceReportTrigger[] = ['notUnderstood', 'nothingHeard', 'wrongReading', 'undone', 'slowOrFailed'];

/** Refetches the reports' list and counts after a change. Not the open report: each fetch of it is logged as an opening. */
function useRefreshReports() {
  const qc = useQueryClient();
  return () =>
    qc.invalidateQueries({
      predicate: (q) => {
        const id = typeof q.queryKey[0] === 'object' ? String((q.queryKey[0] as { _id?: string })._id) : '';
        return id === 'listOperatorVoiceReports' || id === 'getOperatorVoiceReportSummary';
      },
    });
}

/**
 * Voice reports (task 059, prototype 05): failed voice commands people chose to send. Neither who sent one nor from which
 * workspace is shown. Opening a report and listening to it are logged by the API; the recording loads only on Listen.
 */
export function VoiceReports() {
  const { t, i18n } = useTranslation();
  const date = useDate();
  const [status, setStatus] = useState<VoiceReportStatus | ''>('');
  const [trigger, setTrigger] = useState<VoiceReportTrigger | ''>('');
  const [language, setLanguage] = useState<'' | 'en' | 'da'>('');
  const [open, setOpen] = useState<string | null>(null);
  const { data: summary } = useQuery(getOperatorVoiceReportSummaryOptions());
  const query = { ...(status && { status }), ...(trigger && { trigger }), ...(language && { language }) };
  const list = useInfiniteQuery({ ...listOperatorVoiceReportsInfiniteOptions({ query }), ...paging });
  const rows = list.data?.pages.flatMap((p) => p.items) ?? [];
  const length = (r: OperatorVoiceReport) =>
    r.audioSeconds != null ? t('voiceReport.seconds', { seconds: r.audioSeconds.toLocaleString(i18n.language, { maximumFractionDigits: 1 }) }) : t('voiceReport.textOnly');
  const count = (s: VoiceReportStatus) => (summary ? summary[s] : null);

  return (
    <section>
      <Head title={t('operator.nav.voiceReports')} sub={t('operator.voiceReports.lede')} />
      <div className="mb-3 flex flex-wrap items-center gap-2">
        {statuses.map((s) => (
          <Button key={s} aria-pressed={status === s} onClick={() => setStatus(status === s ? '' : s)} className="aria-pressed:border-acc aria-pressed:bg-sel">
            {t(`operator.voiceReports.${s}`)} {count(s) != null && <b className="font-mono">{count(s)}</b>}
          </Button>
        ))}
        <select aria-label={t('operator.voiceReports.what')} value={trigger} onChange={(e) => setTrigger(e.target.value as VoiceReportTrigger | '')} className={field}>
          <option value="">{t('operator.voiceReports.anyTrigger')}</option>
          {triggers.map((x) => (
            <option key={x} value={x}>
              {t(`voiceReport.trigger.${x}`)}
            </option>
          ))}
        </select>
        <select aria-label={t('operator.voiceReports.language')} value={language} onChange={(e) => setLanguage(e.target.value as '' | 'en' | 'da')} className={field}>
          <option value="">{t('operator.voiceReports.anyLanguage')}</option>
          <option value="en">{t('voiceReport.language.en')}</option>
          <option value="da">{t('voiceReport.language.da')}</option>
        </select>
        {summary && (
          <span className="text-sm text-mute">
            {t('operator.voiceReports.corpusCases')}: <b className="font-mono">{summary.corpusCases}</b>
          </span>
        )}
      </div>
      <div className="grid items-start gap-4 lg:grid-cols-[minmax(0,3fr)_minmax(0,2fr)]">
        <div>
          <Table
            empty={!!list.data && rows.length === 0}
            head={
              <>
                <th className={th}>{t('operator.voiceReports.sent')}</th>
                <th className={th}>{t('operator.voiceReports.what')}</th>
                <th className={th}>{t('operator.voiceReports.language')}</th>
                <th className={`${th} text-right`}>{t('operator.voiceReports.length')}</th>
                <th className={th}>{t('operator.voiceReports.statusCol')}</th>
                <th className={`${th} text-right`}>{t('operator.voiceReports.left')}</th>
              </>
            }
          >
            {rows.map((r) => (
              <tr
                key={r.id}
                tabIndex={0}
                data-testid="voice-report-row"
                aria-selected={open === r.id}
                onClick={() => setOpen(r.id)}
                onKeyDown={(e) => {
                  if (e.key === 'Enter' || e.key === ' ') {
                    e.preventDefault();
                    setOpen(r.id);
                  }
                }}
                className="cursor-pointer hover:bg-sel/50 aria-selected:bg-sel"
              >
                <td className={td}>{date(r.sentAt)}</td>
                <td className={td}>
                  {t(`voiceReport.trigger.${r.trigger}`)} {r.corpusCase && <Chip tone="acc">{t('operator.voiceReports.test')}</Chip>}
                </td>
                <td className={td}>{t(`voiceReport.language.${r.language === 'da' ? 'da' : 'en'}`)}</td>
                <td className={`${td} text-right font-mono`}>{length(r)}</td>
                <td className={td}>{t(`operator.voiceReports.status.${r.status}`)}</td>
                <td className={`${td} text-right ${r.status === 'new' && r.daysLeft < 8 ? 'text-bad' : ''}`}>
                  {t('operator.voiceReports.days', { count: r.daysLeft })}
                </td>
              </tr>
            ))}
          </Table>
          <More query={list} />
        </div>
        <section className="flex flex-col gap-3 rounded-r2 border border-line bg-panel p-4 lg:sticky lg:top-4">
          {open ? <Report key={open} id={open} onGone={() => setOpen(null)} /> : <p className="text-mute">{t('operator.voiceReports.pick')}</p>}
        </section>
      </div>
    </section>
  );
}

function Report({ id, onGone }: { id: string; onGone(): void }) {
  const { t } = useTranslation();
  // Every opening is fetched, and so logged; no refetch in the background, which would log one nobody made.
  const detail = useQuery({ ...getOperatorVoiceReportOptions({ path: { id } }), staleTime: Infinity, gcTime: 0 });
  if (detail.isError) return <p role="alert">{t('operator.failed')}</p>;
  if (!detail.data) return <p className="text-mute">{t('common.loading')}</p>;
  return <ReportBody detail={detail.data} onGone={onGone} />;
}

function ReportBody({ detail, onGone }: { detail: OperatorVoiceReportDetail; onGone(): void }) {
  const { t } = useTranslation();
  const toast = useToast();
  const qc = useQueryClient();
  const refresh = useRefreshReports();
  const { report: r, content } = detail;
  const [note, setNote] = useState(detail.operatorNote ?? '');
  const [asking, setAsking] = useState<'close' | 'delete' | null>(null);
  const update = useMutation({
    ...updateOperatorVoiceReportMutation(),
    onSuccess: (updated, vars) => {
      // The answer is the report; the text stays as it was, unless closing deleted it.
      qc.setQueryData<OperatorVoiceReportDetail>(getOperatorVoiceReportQueryKey({ path: { id: updated.id } }), (d) =>
        d && { report: updated, content: updated.status === 'closed' ? null : d.content, operatorNote: updated.status === 'closed' ? null : (vars.body.note ?? d.operatorNote) },
      );
      if (vars.body.status === 'closed') toast.info(t('operator.voiceReports.deleted'));
      else if (vars.body.note != null) toast.info(t('operator.voiceReports.saved'));
      setAsking(null);
      return refresh();
    },
    onError: () => toast.error(t('operator.failed')),
  });
  const remove = useMutation({
    ...deleteOperatorVoiceReportMutation(),
    onSuccess: () => {
      toast.info(t('operator.voiceReports.deleted'));
      onGone();
      return refresh();
    },
    onError: () => toast.error(t('operator.failed')),
  });
  const path = { id: r.id };
  const busy = update.isPending || remove.isPending;

  return (
    <>
      <h2 className="text-lg font-semibold">{t(`voiceReport.trigger.${r.trigger}`)}</h2>
      {!content ? (
        <p>{t('operator.voiceReports.contentGone')}</p>
      ) : (
        <>
          {r.audioSeconds != null && <StoredRecording id={r.id} operator seconds={r.audioSeconds} />}
          <div className="flex flex-col gap-1.5 text-sm">
            <ReportText
              content={content}
              heard={t('operator.voiceReports.heard')}
              understood={t('operator.voiceReports.understood')}
              note={t('operator.voiceReports.theirNote')}
            />
            <p className="text-mute">
              <b>{t('operator.voiceReports.context')}</b> {contextLine(content)}
              {content.reading && ` · ${content.reading.extractor}`}
            </p>
          </div>
          <label className="flex items-center gap-2">
            <input
              type="checkbox"
              checked={r.corpusCase}
              disabled={busy}
              onChange={(e) => update.mutate({ path, body: { corpusCase: e.target.checked } })}
            />
            {t('operator.voiceReports.corpusCase')}
          </label>
          <label className="flex flex-col gap-1">
            <span className="text-sm font-semibold">{t('operator.voiceReports.ourNote')}</span>
            <textarea rows={2} maxLength={500} value={note} onChange={(e) => setNote(e.target.value)} className="w-full resize-y rounded-r1 border border-line bg-panel px-2 py-1.5" />
          </label>
          {note !== (detail.operatorNote ?? '') && (
            <Button className="self-start" disabled={busy} onClick={() => update.mutate({ path, body: { note } })}>
              {t('operator.voiceReports.saveNote')}
            </Button>
          )}
        </>
      )}
      {asking ? (
        <div role="alertdialog" aria-label={t(asking === 'close' ? 'operator.voiceReports.close' : 'operator.voiceReports.delete')} className="flex flex-col gap-2 rounded-r2 bg-sunk p-3">
          <p>{t(asking === 'close' ? 'operator.voiceReports.closeConfirm' : 'operator.voiceReports.deleteConfirm')}</p>
          <div className="flex flex-wrap gap-2">
            <Button
              autoFocus
              disabled={busy}
              className="text-bad!"
              onClick={() => (asking === 'close' ? update.mutate({ path, body: { status: 'closed' } }) : remove.mutate({ path }))}
            >
              {t('operator.voiceReports.yes')}
            </Button>
            <Button onClick={() => setAsking(null)}>{t('common.cancel')}</Button>
          </div>
        </div>
      ) : (
        <div className="flex flex-wrap gap-2">
          {r.status === 'new' && (
            <Button variant="primary" disabled={busy} onClick={() => update.mutate({ path, body: { status: 'fixing' } })}>
              {t('operator.voiceReports.startFixing')}
            </Button>
          )}
          {r.status !== 'closed' && <Button onClick={() => setAsking('close')}>{t('operator.voiceReports.close')}</Button>}
          <Button className="text-bad!" onClick={() => setAsking('delete')}>
            {t('operator.voiceReports.delete')}
          </Button>
        </div>
      )}
    </>
  );
}
