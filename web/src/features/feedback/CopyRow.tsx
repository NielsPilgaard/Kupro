import { Check, type LucideIcon } from 'lucide-react';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from '../../components/ui';

/** A line of text with a button that copies something not shown, such as a link or a prompt. */
export function CopyRow({ hint, label, text, icon: Icon, testId }: { hint: string; label: string; text: string; icon: LucideIcon; testId: string }) {
  const { t } = useTranslation();
  const [copied, setCopied] = useState(false);
  return (
    <div className="flex flex-wrap items-center gap-3 rounded-r2 bg-sunk px-3 py-2.5 text-sm">
      <span className="min-w-48 flex-1">{hint}</span>
      <Button
        onClick={() =>
          void navigator.clipboard.writeText(text).then(() => {
            setCopied(true);
            setTimeout(() => setCopied(false), 1500);
          })
        }
        data-testid={testId}
      >
        {copied ? <Check size={16} strokeWidth={2} aria-hidden="true" /> : <Icon size={16} strokeWidth={1.5} aria-hidden="true" />}
        {copied ? t('settings.copied') : label}
      </Button>
    </div>
  );
}
