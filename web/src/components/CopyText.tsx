import { Check, Copy } from 'lucide-react';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from './ui';

/** A command or secret in a box, with a button that copies it. */
export function CopyText({ text, plain = false }: { text: string; plain?: boolean }) {
  const { t } = useTranslation();
  const [copied, setCopied] = useState(false);
  const copy = async () => {
    await navigator.clipboard.writeText(text);
    setCopied(true);
    setTimeout(() => setCopied(false), 1500);
  };
  return (
    <div className={`flex items-start gap-2 ${plain ? '' : 'rounded-r1 border border-line bg-panel p-2'}`}>
      <code className="min-w-0 flex-1 font-mono text-sm break-all whitespace-pre-wrap select-all">{text}</code>
      <Button variant="ghost" className="h-6 shrink-0 px-1.5" aria-label={copied ? t('settings.copied') : t('settings.copy')} title={t('settings.copy')} onClick={() => void copy()}>
        {copied ? <Check size={14} strokeWidth={2} aria-hidden="true" className="text-acc-ink" /> : <Copy size={14} strokeWidth={1.5} aria-hidden="true" />}
      </Button>
    </div>
  );
}
