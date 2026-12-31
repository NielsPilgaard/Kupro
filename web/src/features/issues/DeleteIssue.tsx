import { useQuery } from '@tanstack/react-query';
import { Ellipsis, Trash2 } from 'lucide-react';
import { useEffect, useId, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { useTranslation } from 'react-i18next';
import { getIssueDeletionOptions, getWorkspaceOptions } from '../../api/gen/@tanstack/react-query.gen';
import type { DeletionBlockerKind, IssueDeletionCheck } from '../../api/gen/types.gen';
import { useDeleteIssue, useIssue, useUpdateIssue } from '../../api/issues';
import { useCloseWithTime } from '../../api/time';
import { Dialog } from '../../components/Dialog';
import { Button } from '../../components/ui';

/** The panel header's "More" menu. Guests can't delete, and delete is all it holds, so they don't get it. */
export function IssueMenu({ workspace, issueKey }: { workspace: string; issueKey: string }) {
  const { t } = useTranslation();
  const { data: info } = useQuery(getWorkspaceOptions({ path: { workspace } }));
  const [open, setOpen] = useState(false);
  const [deleting, setDeleting] = useState(false);
  const root = useRef<HTMLDivElement>(null);
  const trigger = useRef<HTMLButtonElement>(null);
  const item = useRef<HTMLButtonElement>(null);

  useEffect(() => {
    if (!open) return;
    item.current?.focus();
    const onDown = (e: PointerEvent) => {
      if (!root.current?.contains(e.target as Node)) setOpen(false);
    };
    document.addEventListener('pointerdown', onDown);
    return () => document.removeEventListener('pointerdown', onDown);
  }, [open]);

  if (!info || info.role === 'guest') return null;
  return (
    <div ref={root} className="relative">
      <button
        ref={trigger}
        type="button"
        aria-haspopup="menu"
        aria-expanded={open}
        aria-label={t('issue.more')}
        title={t('issue.more')}
        onClick={() => setOpen(!open)}
        className="block rounded-r1 p-1 text-mute hover:bg-sel hover:text-ink aria-expanded:bg-sel"
      >
        <Ellipsis size={16} strokeWidth={1.5} />
      </button>
      {open && (
        <div
          role="menu"
          aria-label={t('issue.more')}
          className="absolute top-full right-0 z-20 mt-1 rounded-r2 border border-line bg-panel p-1 shadow-float"
          onKeyDown={(e) => {
            e.stopPropagation();
            if (e.key !== 'Escape' && e.key !== 'Tab') return;
            e.preventDefault();
            setOpen(false);
            trigger.current?.focus();
          }}
        >
          <button
            ref={item}
            type="button"
            role="menuitem"
            onClick={() => {
              // Focus goes back to the trigger first, so it returns there when the dialog closes.
              trigger.current?.focus();
              setOpen(false);
              setDeleting(true);
            }}
            className="flex h-8 w-full items-center gap-2 rounded-r1 px-2 whitespace-nowrap text-bad hover:bg-sel"
          >
            <Trash2 size={16} strokeWidth={1.5} aria-hidden="true" />
            {t('issue.delete.menu')}
          </button>
        </div>
      )}
      {/* Out of the panel: on a phone its stacking order is below the tab bar's. */}
      {deleting && createPortal(<DeleteIssueDialog workspace={workspace} issueKey={issueKey} onClose={() => setDeleting(false)} />, document.body)}
    </div>
  );
}

/** Says what goes and asks, or says why it can't be deleted and offers Canceled instead (task 060 §7). */
function DeleteIssueDialog({ workspace, issueKey, onClose }: { workspace: string; issueKey: string; onClose(): void }) {
  const { t } = useTranslation();
  // What it counts and what blocks it change with every comment and time entry, so it is asked for each time.
  const { data: check, isError, refetch } = useQuery({ ...getIssueDeletionOptions({ path: { workspace, key: issueKey } }), staleTime: 0, gcTime: 0, retry: false });
  const remove = useDeleteIssue(workspace, issueKey);
  const { mutate: update } = useUpdateIssue(workspace);
  const closeWithTime = useCloseWithTime(workspace);
  const { data: issue } = useIssue(workspace, issueKey);
  const changed = (remove.error as { status?: number } | null)?.status === 409;
  const blocked = !!check && check.blockers.length > 0;
  const title = !check
    ? t('issue.delete.menu')
    : blocked
      ? t('issue.delete.blockedTitle', { key: check.key })
      : check.subIssues > 0
        ? t('issue.delete.titleWith', { key: check.key, count: check.subIssues })
        : t('issue.delete.title', { key: check.key });

  const cancel = () => {
    onClose();
    void closeWithTime(issueKey, 'canceled', () => update({ path: { workspace, key: issueKey }, body: { state: 'canceled' } }));
  };
  const confirm = () => {
    if (!check) return;
    remove.mutate(
      { path: { workspace, key: check.key }, query: { withSubIssues: check.subIssues > 0, version: check.version } },
      { onError: () => void refetch() },
    );
  };

  return (
    <Dialog label={title} focusKey={blocked ? 'blocked' : 'ask'} onClose={onClose}>
      <h2 className="text-md font-semibold">{title}</h2>
      {!check && !isError && <p className="text-mute">{t('common.loading')}</p>}
      {isError && <p className="text-bad">{t('issue.delete.checkFailed')}</p>}
      {check && (blocked ? <Blockers check={check} canceled={issue?.state === 'canceled'} /> : <Goes check={check} />)}
      {remove.isError && (
        <p role="alert" className="text-sm text-bad">
          {t(changed ? 'issue.delete.changed' : 'issue.delete.failed', { key: check?.key ?? issueKey })}
        </p>
      )}
      <div className="flex flex-wrap justify-end gap-2">
        <Button data-autofocus onClick={onClose}>
          {t(blocked ? 'common.close' : 'common.cancel')}
        </Button>
        {blocked
          ? issue && issue.state !== 'canceled' && <Button onClick={cancel}>{t('issue.delete.markCanceled')}</Button>
          : (
            <Button variant="danger" disabled={!check || remove.isPending} onClick={confirm}>
              {check && check.subIssues > 0 ? t('issue.delete.confirmMany', { count: check.subIssues + 1 }) : t('issue.delete.confirm')}
            </Button>
          )}
      </div>
    </Dialog>
  );
}

function Goes({ check }: { check: IssueDeletionCheck }) {
  const { t } = useTranslation();
  const parts = [
    check.comments > 0 && t('issue.delete.comments', { count: check.comments }),
    check.files > 0 && t('issue.delete.files', { count: check.files }),
    check.decisions > 0 && t('issue.delete.decisions', { count: check.decisions }),
    check.reviews > 0 && t('issue.delete.reviews', { count: check.reviews }),
  ].filter(Boolean);
  return parts.length > 0 ? <p>{t('issue.delete.goes', { what: parts.join(', ') })}</p> : null;
}

const reasons: DeletionBlockerKind[] = ['notCreator', 'time', 'closedSprint'];

function Blockers({ check, canceled }: { check: IssueDeletionCheck; canceled: boolean }) {
  const { t } = useTranslation();
  const id = useId();
  const more = check.blockerCount - check.blockers.length;
  return (
    <>
      <div className="flex max-h-[40vh] flex-col gap-2 overflow-auto">
        {reasons.map((kind) => {
          const keys = check.blockers.filter((b) => b.kind === kind).map((b) => b.issueKey);
          return keys.length === 0 ? null : (
            <div key={kind}>
              <p id={`${id}-${kind}`}>{t(`issue.delete.blocked.${kind}`)}</p>
              <ul aria-labelledby={`${id}-${kind}`} className="flex flex-wrap gap-x-3 font-mono text-sm text-mute">
                {keys.map((key) => (
                  <li key={key}>{key}</li>
                ))}
              </ul>
            </div>
          );
        })}
        {more > 0 && <p className="text-sm text-mute">{t('issue.delete.moreBlockers', { count: more })}</p>}
      </div>
      {!canceled && <p className="text-sm text-mute">{t('issue.delete.cancelHint')}</p>}
    </>
  );
}
