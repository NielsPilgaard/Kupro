import { useParams, useSearch } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { isFeedbackKey } from './feedbackKeys';
import { InstallSteps } from './InstallSteps';

/**
 * `/install/:key?site=…` (task 047, prototype 07's hand-off link): the install steps for whoever edits the site, without
 * signing in. Only the publishable key is on it, and it changes nothing.
 */
export function InstallGuidePage() {
  const { t } = useTranslation();
  const { key } = useParams({ strict: false }) as { key: string };
  const { site } = useSearch({ strict: false }) as { site?: string };
  const name = site || t('feedback.guide.yourSite');
  return (
    <main className="mx-auto flex w-full max-w-3xl min-w-0 flex-col gap-5 p-6 max-sm:p-4">
      <p className="font-display text-lg font-bold">Kupro</p>
      <section className="flex flex-col gap-2">
        <h1 className="font-display text-2xl font-semibold">{t('feedback.guide.title', { site: name })}</h1>
        <p className="max-w-[62ch] text-md">{t('feedback.guide.lede', { site: name })}</p>
      </section>
      {isFeedbackKey(key) ? (
        <div className="rounded-r2 border border-line bg-panel p-4">
          <InstallSteps keyValue={key} site={name} />
        </div>
      ) : (
        <p role="alert" className="text-bad">
          {t('feedback.guide.badLink')}
        </p>
      )}
      <p className="text-sm text-mute">{t('feedback.guide.footer')}</p>
    </main>
  );
}
