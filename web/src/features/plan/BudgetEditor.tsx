import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { deleteProjectBudgetMutation, getWorkspaceOptions, setProjectBudgetMutation } from '../../api/gen/@tanstack/react-query.gen';
import type { PlanBudget } from '../../api/gen/types.gen';
import { useToast } from '../../components/Toasts';
import { Button } from '../../components/ui';
import { useHours } from '../../lib/format';
import { budgetError, parseHours, shareOf, type BudgetError } from './budget';

/**
 * A project's optional hour budget in its plan row (task 058, prototype 01): "7,940 of 11,000h planned" over a meter,
 * edited in place. Without a budget it is one quiet link. Logged hours are there for Owners only: the API leaves them out
 * for everyone else (ADR-021).
 */
export function BudgetEditor({ workspace, projectKey, budget }: { workspace: string; projectKey: string; budget: PlanBudget | null }) {
  const { t, i18n } = useTranslation();
  const hours = useHours();
  const [open, setOpen] = useState(false);
  const trigger = useRef<HTMLButtonElement>(null);
  const { data: info } = useQuery(getWorkspaceOptions({ path: { workspace } }));
  const readOnly = !info || info.role === 'guest';
  const close = () => {
    setOpen(false);
    trigger.current?.focus();
  };
  const form = open && <BudgetForm workspace={workspace} projectKey={projectKey} budget={budget} onClose={close} />;

  if (!budget) {
    return readOnly ? null : (
      <>
        <button ref={trigger} type="button" aria-expanded={open} onClick={() => setOpen(true)} className="shrink-0 rounded-r1 text-xs text-mute hover:text-ink hover:underline">
          {t('plan.setBudget')}
        </button>
        {form}
      </>
    );
  }

  const number = new Intl.NumberFormat(i18n.language, { maximumFractionDigits: 1 });
  const date = new Intl.DateTimeFormat(i18n.language, { day: 'numeric', month: 'short', year: 'numeric', timeZone: 'UTC' });
  const logged = budget.loggedHours ?? null;
  const over = budget.plannedHours - budget.hours;
  const use = [t('plan.budgetPlanned', { planned: number.format(budget.plannedHours), budget: hours(budget.hours) }), over > 0 && t('plan.budgetOver', { hours: hours(over) })]
    .filter(Boolean)
    .join(', ');
  const loggedText = logged !== null && t('plan.budgetLogged', { hours: hours(logged) });
  const meter = [use, loggedText, budget.paceHours !== null && t('plan.budgetPace', { hours: hours(budget.paceHours) })].filter(Boolean).join(' · ');
  const line = `truncate rounded-r1 text-left text-xs ${over > 0 ? 'text-bad' : ''}`;

  return (
    <>
      {readOnly ? (
        <span className={line}>{use}</span>
      ) : (
        <button ref={trigger} type="button" aria-expanded={open} onClick={() => setOpen(true)} title={t('plan.editBudget')} className={`${line} hover:underline`}>
          {use}
        </button>
      )}
      <div role="img" aria-label={meter} title={meter} className="relative my-0.5 h-1.5 rounded-[3px] bg-line">
        <span className={`absolute inset-y-0 left-0 rounded-[3px] ${over > 0 ? 'bg-bad/50' : 'bg-acc/45'}`} style={{ width: `${shareOf(budget.plannedHours, budget.hours)}%` }} />
        {logged !== null && (
          <span className={`absolute inset-y-0 left-0 rounded-[3px] ${logged > budget.hours ? 'bg-bad' : 'bg-acc'}`} style={{ width: `${shareOf(logged, budget.hours)}%` }} />
        )}
        {budget.paceHours !== null && <span className="absolute -inset-y-0.5 w-0.5 -translate-x-1/2 bg-ink" style={{ left: `${shareOf(budget.paceHours, budget.hours)}%` }} />}
      </div>
      <span className="truncate text-xs text-mute">
        {[loggedText, budget.to ? t('plan.budgetUntil', { date: date.format(new Date(budget.to)) }) : t('plan.budgetNoEnd')].filter(Boolean).join(' · ')}
      </span>
      {form}
    </>
  );
}

function BudgetForm({ workspace, projectKey, budget, onClose }: { workspace: string; projectKey: string; budget: PlanBudget | null; onClose(): void }) {
  const { t, i18n } = useTranslation();
  const qc = useQueryClient();
  const toast = useToast();
  const [total, setTotal] = useState(budget ? new Intl.NumberFormat(i18n.language, { useGrouping: false, maximumFractionDigits: 2 }).format(budget.hours) : '');
  const [from, setFrom] = useState(budget?.from ?? '');
  const [to, setTo] = useState(budget?.to ?? '');
  const [error, setError] = useState<BudgetError | null>(null);
  const done = {
    onSuccess: () => {
      onClose();
      void qc.invalidateQueries({ predicate: (q) => (q.queryKey[0] as { _id?: string })._id === 'getPlan' });
    },
    onError: () => toast.error(t('plan.budgetFailed')),
  };
  const save = useMutation({ ...setProjectBudgetMutation(), ...done });
  const remove = useMutation({ ...deleteProjectBudgetMutation(), ...done });
  const path = { workspace, key: projectKey };
  const busy = save.isPending || remove.isPending;
  const field = 'h-7 w-full rounded-r1 border border-line bg-panel px-1.5 font-mono text-xs';

  return (
    <form
      data-keep-panel
      noValidate
      className="absolute top-2 left-2 z-30 flex w-72 flex-col gap-2 rounded-r2 border border-line bg-panel p-3 text-xs shadow-float"
      aria-label={t('plan.budgetFor', { key: projectKey })}
      onSubmit={(e) => {
        e.preventDefault();
        const hours = parseHours(total);
        const problem = budgetError(hours, from, to);
        setError(problem);
        if (!problem && hours !== null) save.mutate({ path, body: { hours, from: from || null, to: to || null } });
      }}
      onKeyDown={(e) => e.key === 'Escape' && onClose()}
    >
      <label className="flex flex-col gap-0.5">
        <span className="font-semibold">{t('plan.budgetHours')}</span>
        <input autoFocus inputMode="decimal" value={total} onChange={(e) => setTotal(e.target.value)} placeholder={t('plan.budgetExample')} className={field} />
      </label>
      <div className="grid grid-cols-2 gap-2">
        <label className="flex min-w-0 flex-col gap-0.5">
          <span className="font-semibold">{t('plan.budgetFrom')}</span>
          <input type="date" value={from} onChange={(e) => setFrom(e.target.value)} className={field} />
        </label>
        <label className="flex min-w-0 flex-col gap-0.5">
          <span className="font-semibold">{t('plan.budgetTo')}</span>
          <input type="date" value={to} onChange={(e) => setTo(e.target.value)} className={field} />
        </label>
      </div>
      {error && (
        <p role="alert" className="text-bad">
          {t(`plan.${error}`)}
        </p>
      )}
      <div className="flex justify-end gap-1">
        {budget && (
          <Button variant="ghost" className="mr-auto h-7 px-2 text-xs text-bad!" disabled={busy} onClick={() => remove.mutate({ path })}>
            {t('plan.removeBudget')}
          </Button>
        )}
        <Button variant="ghost" className="h-7 px-2 text-xs" onClick={onClose}>
          {t('common.cancel')}
        </Button>
        <Button variant="primary" type="submit" className="h-7 px-2 text-xs" disabled={busy}>
          {t('plan.save')}
        </Button>
      </div>
    </form>
  );
}
