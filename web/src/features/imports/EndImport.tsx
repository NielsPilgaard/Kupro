import { useMutation, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Trash2, Undo2 } from 'lucide-react';
import { useState } from 'react';
import { createPortal } from 'react-dom';
import { useTranslation } from 'react-i18next';
import { deleteImportMutation, listImportsQueryKey } from '../../api/gen/@tanstack/react-query.gen';
import type { ImportResponse } from '../../api/gen/types.gen';
import { Dialog } from '../../components/Dialog';
import { useToast } from '../../components/Toasts';
import { Button } from '../../components/ui';
import { useImportName } from './sources';

/**
 * Deletes an import that left nothing in Kupro (`deletable`), after asking: a setup nobody finishes, or an undone one
 * (task 061 B4). In a list it is an icon; `compact` makes it one in a narrow window.
 */
export function DeleteImport({ workspace, imp, icon, compact, className = '', onDeleted }: { workspace: string; imp: ImportResponse; icon?: boolean; compact?: boolean; className?: string; onDeleted?(): void }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const toast = useToast();
  const importName = useImportName();
  const [asking, setAsking] = useState(false);
  const label = t('imports.delete.label', { name: importName(imp) });
  const remove = useMutation({
    ...deleteImportMutation(),
    onSuccess: () => {
      setAsking(false);
      toast.info(t('imports.delete.done'));
      onDeleted?.();
    },
    onSettled: () => void qc.invalidateQueries({ queryKey: listImportsQueryKey({ path: { workspace } }) }),
  });

  return (
    <>
      <Button
        variant={icon ? 'ghost' : 'secondary'}
        className={`${icon ? 'h-6 px-1.5' : ''} ${className}`}
        aria-label={icon ? label : undefined}
        title={icon || compact ? label : undefined}
        onClick={() => setAsking(true)}
      >
        <Trash2 size={14} strokeWidth={1.5} aria-hidden="true" />
        {!icon && <span className={compact ? 'max-lg:sr-only' : undefined}>{t('imports.delete.confirm')}</span>}
      </Button>
      {asking &&
        createPortal(
          <Dialog label={t('imports.delete.title')} focusKey="ask" onClose={() => setAsking(false)}>
            <h2 className="text-md font-semibold">{t('imports.delete.title')}</h2>
            <p data-sensitive className="text-mute">{importName(imp)}</p>
            <p>{t('imports.delete.text')}</p>
            {remove.isError && (
              <p role="alert" className="text-sm text-bad">
                {t('imports.delete.failed')}
              </p>
            )}
            <div className="flex flex-wrap justify-end gap-2">
              <Button data-autofocus onClick={() => setAsking(false)}>
                {t('common.cancel')}
              </Button>
              <Button variant="danger" disabled={remove.isPending} onClick={() => remove.mutate({ path: { workspace, id: imp.id } })}>
                {t('imports.delete.confirm')}
              </Button>
            </div>
          </Dialog>,
          document.body,
        )}
    </>
  );
}

/** To the import's page with Undo open: what it deletes and what blocks it are shown there. */
export function UndoImportLink({ workspace, importId, small }: { workspace: string; importId: string; small?: boolean }) {
  const { t } = useTranslation();
  return (
    <Link
      to="/w/$workspace/imports/$importId"
      params={{ workspace, importId }}
      search={{ undo: true }}
      className={`inline-flex items-center gap-2 rounded-r1 border border-line bg-panel hover:bg-sel ${small ? 'h-6 px-2 text-sm' : 'h-[var(--control)] px-3'}`}
    >
      <Undo2 size={14} strokeWidth={1.5} aria-hidden="true" />
      {t('importPage.undo')}
    </Link>
  );
}
