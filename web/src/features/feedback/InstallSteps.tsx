import { Bot } from 'lucide-react';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { CopyText } from '../../components/CopyText';
import { CopyRow } from './CopyRow';
import { agentPrompt, embedLine, npmSnippet, platforms, type Platform } from './feedbackKeys';

/** Each platform's steps for the one line; npm shows its code instead. */
const steps = {
  html: ['feedback.steps.html.1'],
  wordpress: ['feedback.steps.wordpress.1', 'feedback.steps.wordpress.2'],
  shopify: ['feedback.steps.shopify.1', 'feedback.steps.shopify.2'],
  webflow: ['feedback.steps.webflow.1', 'feedback.steps.webflow.2'],
  npm: [],
} as const satisfies Record<Platform, readonly string[]>;

/**
 * A prompt for a coding agent, or what the site is built with, its steps and the one line (or the npm code). Shared with
 * the public guide page that the hand-off link opens.
 */
export function InstallSteps({ keyValue, site }: { keyValue: string; site: string }) {
  const { t } = useTranslation();
  const [platform, setPlatform] = useState<Platform>('html');
  const kupro = window.location.origin;
  return (
    <div className="flex flex-col gap-3">
      <CopyRow
        hint={t('feedback.agentHint')}
        label={t('feedback.copyPrompt')}
        text={agentPrompt(kupro, keyValue, site)}
        icon={Bot}
        testId="feedback-agent-prompt"
      />
      <div className="flex flex-col gap-2">
        <span data-sensitive className="font-semibold">{t('feedback.builtWith', { site })}</span>
        <div role="group" aria-label={t('feedback.builtWith', { site })} className="flex flex-wrap gap-1.5">
          {platforms.map((p) => (
            <button
              key={p}
              type="button"
              aria-pressed={platform === p}
              onClick={() => setPlatform(p)}
              className="h-8 rounded-full border border-line bg-panel px-3 text-sm hover:bg-sel aria-pressed:border-acc aria-pressed:bg-sel aria-pressed:font-semibold aria-pressed:text-acc-ink"
            >
              {t(`feedback.platforms.${p}`)}
            </button>
          ))}
        </div>
      </div>
      {steps[platform].length > 0 && (
        <ol className="flex list-decimal flex-col gap-1 pl-5">
          {steps[platform].map((s) => (
            <li key={s}>{t(s)}</li>
          ))}
        </ol>
      )}
      <div data-testid="feedback-snippet">
        <CopyText text={platform === 'npm' ? npmSnippet(kupro, keyValue) : embedLine(kupro, keyValue)} />
      </div>
      <p className="text-sm text-mute">{t(platform === 'npm' ? 'feedback.npmHint' : 'feedback.oneLine')}</p>
    </div>
  );
}
