import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from '../../components/ui';

// Shared by the operator views (tasks 040, 043 and 044).

export const field = 'h-[var(--control)] min-w-0 rounded-r1 border border-line bg-panel px-2';
export const th = 'sticky top-0 h-[var(--row)] bg-sunk px-2.5 text-left text-xs font-medium whitespace-nowrap text-mute';
export const td = 'h-[var(--row)] border-t border-line px-2.5 whitespace-nowrap';

export function Head({ title, sub, children }: { title: string; sub?: string; children?: ReactNode }) {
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

export function Table({ head, children, empty }: { head: ReactNode; children: ReactNode; empty: boolean }) {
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

export function More({ query }: { query: { hasNextPage: boolean; isFetchingNextPage: boolean; fetchNextPage(): unknown } }) {
  const { t } = useTranslation();
  return query.hasNextPage ? (
    <Button className="mt-3" disabled={query.isFetchingNextPage} onClick={() => void query.fetchNextPage()}>
      {t('operator.more')}
    </Button>
  ) : null;
}

export function Chip({ tone = 'mute', children }: { tone?: 'mute' | 'ok' | 'warn' | 'acc' | 'bad'; children: ReactNode }) {
  const tones = {
    mute: 'bg-sunk text-mute',
    ok: 'bg-ok/15 text-ok',
    warn: 'bg-warn/20 text-warn',
    acc: 'bg-sel text-acc-ink',
    bad: 'bg-bad/15 text-bad',
  };
  return <span className={`inline-flex items-center rounded-full px-2 text-xs whitespace-nowrap ${tones[tone]}`}>{children}</span>;
}
