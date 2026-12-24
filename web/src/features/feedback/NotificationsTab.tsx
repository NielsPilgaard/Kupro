import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Mail, Plus, SquareArrowOutUpRight, X } from 'lucide-react';
import { useId, useState } from 'react';
import { useTranslation } from 'react-i18next';
import {
  addFeedbackNotificationMutation,
  getMeOptions,
  getWorkspaceOptions,
  listFeedbackKeysQueryKey,
  listFeedbackNotificationsOptions,
  listFeedbackNotificationsQueryKey,
  removeFeedbackNotificationMutation,
  resendFeedbackNotificationMutation,
  updateFeedbackKeyMutation,
} from '../../api/gen/@tanstack/react-query.gen';
import type { FeedbackKeyResponse, FeedbackNotify, FeedbackNotifyTargetResponse } from '../../api/gen/types.gen';
import { useToast } from '../../components/Toasts';
import { Button } from '../../components/ui';
import { useDate } from '../../lib/format';
import { errorText } from './feedbackKeys';
import { localToUtcTime, utcToLocalTime } from './utcTime';

const box = 'rounded-r2 border border-line bg-panel p-4';
const segment = 'inline-flex w-fit flex-wrap rounded-r1 bg-sunk p-0.5';
const segmentButton = 'h-[calc(var(--control)-4px)] rounded-r1 px-3 text-sm text-mute aria-pressed:bg-panel aria-pressed:font-semibold aria-pressed:text-ink';
const hows: FeedbackNotify[] = ['each', 'daily', 'off'];

/**
 * A site's Notifications tab (task 079, prototype 09, the owner's pick): how often new reports are emailed, to whom,
 * and what those emails look like. Every typed address confirms first. Parity: `kupro feedback notifications`.
 */
export function NotificationsTab({ workspace, item, site }: { workspace: string; item: FeedbackKeyResponse; site: string }) {
  const { t } = useTranslation();
  const toast = useToast();
  const qc = useQueryClient();
  const path = { workspace, id: item.id };
  const refreshKeys = () => qc.invalidateQueries({ queryKey: listFeedbackKeysQueryKey({ path: { workspace } }) });
  const how = useMutation({ ...updateFeedbackKeyMutation(), onSuccess: refreshKeys, onError: (error) => toast.error(errorText(t, error)) });
  const notify = how.isPending ? (how.variables.body.notify ?? item.notify) : item.notify;

  return (
    <div className="flex flex-col gap-4">
      <section className={`${box} flex flex-col gap-4`}>
        <div className="flex flex-col gap-1">
          <h3 className="font-semibold">{t('feedback.tabs.notifications')}</h3>
          <p className="text-sm text-mute" data-sensitive>
            {t('feedback.notify.lede', { site })}
          </p>
        </div>
        <div className="flex flex-col gap-1.5" role="group" aria-labelledby={`notify-how-${item.id}`}>
          <span id={`notify-how-${item.id}`} className="inline-flex items-center gap-1.5 font-semibold">
            <Mail size={16} strokeWidth={1.5} aria-hidden="true" />
            {t('feedback.notify.how')}
          </span>
          <div className={segment}>
            {hows.map((h) => (
              <button
                key={h}
                type="button"
                aria-pressed={notify === h}
                disabled={how.isPending}
                onClick={() => notify !== h && how.mutate({ path, body: { notify: h } })}
                className={segmentButton}
              >
                {t(`feedback.notify.hows.${h}`)}
              </button>
            ))}
          </div>
          {notify === 'daily' && (
            <DailyTime
              key={item.notifyAtUtc}
              utc={item.notifyAtUtc}
              disabled={how.isPending}
              onSave={(notifyAtUtc) => how.mutate({ path, body: { notifyAtUtc } })}
            />
          )}
          <span className="text-sm text-mute">{t(`feedback.notify.hints.${notify}`)}</span>
        </div>
        {notify !== 'off' && <Recipients workspace={workspace} item={item} />}
      </section>
      {notify !== 'off' && <MailPreview workspace={workspace} item={item} site={site} daily={notify === 'daily'} />}
    </div>
  );
}

/** The daily email's time, on the browser's clock; kept in UTC. Saved on leaving the field or Enter, not per digit. */
function DailyTime({ utc, disabled, onSave }: { utc: string; disabled: boolean; onSave: (utc: string) => void }) {
  const { t } = useTranslation();
  const saved = utcToLocalTime(utc);
  const [time, setTime] = useState(saved);
  const save = () => {
    if (!time) setTime(saved);
    else if (time !== saved) onSave(localToUtcTime(time));
  };
  return (
    <label className="inline-flex w-fit items-center gap-2 text-sm">
      {t('feedback.notify.dailyAt')}
      <input
        type="time"
        value={time}
        disabled={disabled}
        onChange={(e) => setTime(e.target.value)}
        onBlur={save}
        onKeyDown={(e) => e.key === 'Enter' && e.currentTarget.blur()}
        className="h-[var(--control)] rounded-r1 border border-line bg-panel px-2.5"
      />
      <span className="text-mute">{t('feedback.notify.yourTime')}</span>
    </label>
  );
}

function Recipients({ workspace, item }: { workspace: string; item: FeedbackKeyResponse }) {
  const { t } = useTranslation();
  const id = useId();
  const qc = useQueryClient();
  const toast = useToast();
  const path = { workspace, id: item.id };
  const list = useQuery(listFeedbackNotificationsOptions({ path }));
  const { data: me } = useQuery(getMeOptions());
  const [address, setAddress] = useState('');
  const refresh = () =>
    Promise.all([
      qc.invalidateQueries({ queryKey: listFeedbackNotificationsQueryKey({ path }) }),
      qc.invalidateQueries({ queryKey: listFeedbackKeysQueryKey({ path: { workspace } }) }),
    ]);
  const add = useMutation({
    ...addFeedbackNotificationMutation(),
    onSuccess: () => {
      setAddress('');
      return refresh();
    },
  });
  const remove = useMutation({ ...removeFeedbackNotificationMutation(), onSuccess: refresh, onError: (error) => toast.error(errorText(t, error)) });
  const resend = useMutation({ ...resendFeedbackNotificationMutation(), onSuccess: refresh, onError: (error) => toast.error(errorText(t, error)) });
  const mine = me?.email.toLowerCase();

  return (
    <div className="flex flex-col gap-2">
      <span className="font-semibold">{t('feedback.notify.sendTo')}</span>
      {list.isPending && <p className="text-sm text-mute">{t('common.loading')}</p>}
      {list.isError && (
        <p role="alert" className="text-sm text-bad">
          {t('feedback.notify.loadFailed')}
        </p>
      )}
      {list.data &&
        (list.data.length ? (
          <ul className="flex flex-col rounded-r2 border border-line" aria-label={t('feedback.notify.sendTo')}>
            {list.data.map((r) => (
              <li
                key={r.id}
                className="flex flex-wrap items-center gap-x-3 gap-y-1 border-b border-line px-3 py-2 last:border-b-0"
                data-testid="notify-target"
              >
                <span className="inline-flex min-w-0 flex-1 basis-56 items-center gap-2">
                  <Mail size={14} strokeWidth={1.5} aria-hidden="true" className="shrink-0 text-mute" />
                  <span className="truncate font-mono text-sm" data-sensitive>
                    {r.address}
                  </span>
                </span>
                <TargetState target={r} mine={r.address === mine} />
                <span className="ml-auto inline-flex items-center gap-1">
                  {r.state !== 'confirmed' && (
                    <Button
                      variant="ghost"
                      className="h-7 text-sm"
                      disabled={!r.canResend || (resend.isPending && resend.variables.path.target === r.id)}
                      title={r.canResend ? undefined : t('feedback.notify.resendLater')}
                      onClick={() => resend.mutate({ path: { ...path, target: r.id } })}
                    >
                      {t(r.state === 'stopped' ? 'feedback.notify.askAgain' : 'feedback.notify.sendAgain')}
                    </Button>
                  )}
                  <button
                    type="button"
                    aria-label={t('feedback.notify.remove', { address: r.address })}
                    disabled={remove.isPending}
                    onClick={() => remove.mutate({ path: { ...path, target: r.id } })}
                    className="inline-flex size-7 items-center justify-center rounded-r1 text-mute hover:bg-sel hover:text-ink disabled:opacity-40"
                  >
                    <X size={14} strokeWidth={1.5} aria-hidden="true" />
                  </button>
                </span>
              </li>
            ))}
          </ul>
        ) : (
          <p className="rounded-r1 bg-sunk px-3 py-2 text-sm" data-testid="notify-empty">
            {t('feedback.notify.empty')}
          </p>
        ))}
      {/* The API's answer, in the Owner's language, rather than the browser's own check. */}
      <form
        noValidate
        className="flex flex-wrap gap-2"
        onSubmit={(e) => {
          e.preventDefault();
          if (address.trim()) add.mutate({ path, body: { address: address.trim() } });
        }}
      >
        <input
          id={`${id}-address`}
          type="email"
          value={address}
          onChange={(e) => {
            setAddress(e.target.value);
            add.reset();
          }}
          aria-label={t('feedback.notify.address')}
          placeholder="support@example.com"
          maxLength={320}
          className="h-[var(--control)] max-w-80 min-w-0 flex-1 rounded-r1 border border-line bg-panel px-2.5"
        />
        <Button type="submit" disabled={!address.trim() || add.isPending}>
          <Plus size={16} strokeWidth={1.5} aria-hidden="true" />
          {t('feedback.create')}
        </Button>
      </form>
      {add.isError && (
        <p role="alert" className="text-sm text-bad">
          {errorText(t, add.error)}
        </p>
      )}
      <span className="text-sm text-mute">{t('feedback.notify.addHint')}</span>
    </div>
  );
}

function TargetState({ target, mine }: { target: FeedbackNotifyTargetResponse; mine: boolean }) {
  const { t } = useTranslation();
  const date = useDate();
  const [dot, text] =
    target.state === 'confirmed'
      ? ['bg-ok', mine ? t('feedback.notify.states.you') : t('feedback.notify.states.confirmed', { date: date(target.confirmedAt ?? target.createdAt) })]
      : target.state === 'waiting'
        ? ['bg-warn', t('feedback.notify.states.waiting', { date: date(target.confirmSentAt ?? target.createdAt) })]
        : ['bg-bad', t('feedback.notify.states.stopped')];
  return (
    <span className="inline-flex items-center gap-2 text-sm text-mute" data-testid="notify-state">
      <span aria-hidden="true" className={`size-2 shrink-0 rounded-full ${dot}`} />
      {text}
    </span>
  );
}

type Mail = 'report' | 'confirm';

/** What an address gets, in the language of the Owner looking: a report (or the day's) and the confirm email. */
function MailPreview({ workspace, item, site, daily }: { workspace: string; item: FeedbackKeyResponse; site: string; daily: boolean }) {
  const { t } = useTranslation();
  const [mail, setMail] = useState<Mail>('report');
  const { data: info } = useQuery(getWorkspaceOptions({ path: { workspace } }));
  const { data: me } = useQuery(getMeOptions());
  const reference = `${item.project}-142`;
  const name = info?.name ?? workspace;
  const subject =
    mail === 'confirm'
      ? t('feedback.notify.mail.confirmSubject', { site })
      : daily
        ? t('feedback.notify.mail.dailySubject', { site, count: 3 })
        : t('feedback.notify.mail.reportSubject', { site, reference });

  return (
    <section className={`${box} flex flex-col gap-3`}>
      <div className="flex flex-wrap items-center gap-2">
        <h3 className="flex-1 font-semibold">{t('feedback.notify.mail.title')}</h3>
        <div className={segment} role="group" aria-label={t('feedback.notify.mail.title')}>
          {(['report', 'confirm'] as Mail[]).map((m) => (
            <button key={m} type="button" aria-pressed={mail === m} onClick={() => setMail(m)} className={segmentButton}>
              {t(m === 'confirm' ? 'feedback.notify.mail.confirmTab' : daily ? 'feedback.notify.mail.dailyTab' : 'feedback.notify.mail.reportTab')}
            </button>
          ))}
        </div>
      </div>
      <div className="flex flex-col rounded-r2 border border-line" data-testid="notify-mail">
        <div className="flex flex-col gap-0.5 border-b border-line bg-sunk px-3.5 py-2.5 text-sm">
          <b data-sensitive>{subject}</b>
          <span className="text-mute">{t('feedback.notify.mail.from')}</span>
        </div>
        <div className="flex flex-col gap-3 px-3.5 py-3 text-sm" data-sensitive>
          {mail === 'confirm' ? (
            <>
              <p>{t('feedback.notify.mail.confirmBody', { owner: me?.displayName ?? '', workspace: name, site })}</p>
              <span className="w-fit rounded-r1 bg-acc px-3 py-1.5 font-semibold text-on-acc">{t('feedback.notify.mail.confirmButton')}</span>
              <p className="text-mute">{t('feedback.notify.mail.confirmIgnore')}</p>
            </>
          ) : daily ? (
            <>
              <p>{t('feedback.notify.mail.dailyBody', { site, count: 3 })}</p>
              <ul className="list-disc pl-5">
                <li>
                  <b>{reference}</b> · “{t('feedback.notify.mail.quote')}”
                </li>
                <li>
                  <b>{`${item.project}-143`}</b> · “{t('feedback.notify.mail.quote2')}”
                </li>
                <li>
                  <b>{`${item.project}-144`}</b>
                </li>
              </ul>
              <OpenButton text={t('feedback.notify.mail.seeThem')} />
            </>
          ) : (
            <>
              <p>{t('feedback.notify.mail.reportBody', { site, reference })}</p>
              <blockquote className="border-l-2 border-line pl-3 text-ink">“{t('feedback.notify.mail.quote')}”</blockquote>
              <p className="text-xs text-mute">{t('feedback.notify.mail.quoteHint')}</p>
              <OpenButton text={t('feedback.notify.mail.open', { reference })} />
            </>
          )}
          <p className="border-t border-line pt-2 text-xs text-mute">
            {t(mail === 'confirm' ? 'feedback.notify.mail.confirmFooter' : 'feedback.notify.mail.footer', { workspace: name })}
          </p>
        </div>
      </div>
      <p className="text-sm text-mute" data-sensitive>
        {t('feedback.notify.mail.account', { workspace: name })}
      </p>
    </section>
  );
}

function OpenButton({ text }: { text: string }) {
  return (
    <span className="inline-flex w-fit items-center gap-1.5 rounded-r1 bg-acc px-3 py-1.5 font-semibold text-on-acc">
      <SquareArrowOutUpRight size={14} strokeWidth={1.75} aria-hidden="true" />
      {text}
    </span>
  );
}
