import { useMutation } from '@tanstack/react-query';
import { useSearch } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { confirmFeedbackEmailsMutation, stopFeedbackEmailsMutation } from '../../api/gen/@tanstack/react-query.gen';
import { Button } from '../../components/ui';
import { Wordmark } from '../../components/Wordmark';
import { Centered } from '../workspace/WorkspacePages';

/**
 * `/feedback-emails/confirm` and `/feedback-emails/stop` (task 047 §3): the links in the emails to people who sent feedback, who have no
 * account here, and in the emails about a site's new reports (task 079), whose tokens start with `n.`. A button does it, not opening the page: mail scanners open every link. Not under `/feedback/`, where
 * nginx serves the widget's files.
 */
export function FeedbackEmailsPage({ step }: { step: 'confirm' | 'stop' }) {
  const { t } = useTranslation();
  const { token } = useSearch({ strict: false }) as { token?: string };
  const confirm = useMutation(confirmFeedbackEmailsMutation());
  const stop = useMutation(stopFeedbackEmailsMutation());
  const press = step === 'confirm' ? confirm : stop;
  const invalid = !token || (press.error as { code?: string } | null)?.code === 'link_invalid';
  const part = invalid ? 'invalid' : press.isSuccess ? 'done' : 'ask';
  const text = token?.startsWith('n.') ? (step === 'confirm' ? 'notifyConfirm' : 'notifyStop') : step;

  return (
    <Centered>
      <Wordmark />
      <div role={part === 'ask' ? undefined : 'status'} className="flex flex-col gap-2 self-stretch">
        <h1 className="font-display text-2xl font-bold">{t(`feedback.emails.${text}.${part}Title`)}</h1>
        <p className="text-mute">{t(`feedback.emails.${text}.${part}`)}</p>
      </div>
      {part === 'ask' && (
        <Button variant="primary" className="self-start" disabled={press.isPending} onClick={() => press.mutate({ body: { token: token! } })}>
          {t(`feedback.emails.${text}.button`)}
        </Button>
      )}
      {part === 'ask' && press.isError && (
        <p role="alert" className="self-start text-sm text-bad">
          {t('feedback.emails.failed')}
        </p>
      )}
    </Centered>
  );
}
