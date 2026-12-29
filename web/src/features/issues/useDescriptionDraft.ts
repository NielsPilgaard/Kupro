import { useEffect, useRef, useState, useSyncExternalStore, type RefObject, type SetStateAction } from 'react';
import { useTranslation } from 'react-i18next';
import { useUpdateIssue } from '../../api/issues';
import type { IssueDetail } from '../../api/gen/types.gen';
import { useToast } from '../../components/Toasts';
import { joinImportBlock, splitImportBlock } from './importBlock';

/** Sent with `description_changed`: the version the server is at and what changed since the draft's, or else its whole text. */
type DescriptionChange = { version: number; diff: string; description?: string | null };
type Refused = { draft: string; conflict: DescriptionChange };

/** Refused drafts by issue, outside the panel, so closing it or opening another issue doesn't lose one. */
const refusedDrafts = new Map<string, Refused>();
const listeners = new Set<() => void>();
const subscribe = (listener: () => void) => {
  listeners.add(listener);
  return () => void listeners.delete(listener);
};
function setRefused(id: string, value: Refused | null) {
  if (value) refusedDrafts.set(id, value);
  else refusedDrafts.delete(id);
  listeners.forEach((listener) => listener());
}

/**
 * The description being written, with the version it started from (task 091). A save names that version, so it can't
 * overwrite a change the person hasn't seen: the server refuses, the draft stays, and `conflict` has what changed.
 * The draft is the body only: an import's block is read-only and goes back on at save.
 * `section` is where the conflict shows: null while another tab does, or the panel is closed.
 */
export function useDescriptionDraft(workspace: string, issue: IssueDetail, section: RefObject<HTMLElement | null>) {
  const { mutateAsync } = useUpdateIssue(workspace);
  const toast = useToast();
  const { t } = useTranslation();
  const id = `${workspace}/${issue.key}`;
  const refused = useSyncExternalStore(subscribe, () => refusedDrafts.get(id));
  const { body: remote, block } = splitImportBlock(issue.description ?? '');
  const [own, setOwn] = useState({ draft: remote, text: remote, version: issue.version });
  /** The version a save under way will leave, or undefined if it fails. */
  const pending = useRef<Promise<number | undefined> | null>(null);

  // A newer text replaces an untouched draft. A list row has the version but no text, so the same version counts too.
  const newer = issue.version > own.version || (issue.version === own.version && remote !== own.text);
  if (newer && !refused && (own.draft === own.text || own.draft === remote)) {
    setOwn({ draft: remote, text: remote, version: issue.version });
  }

  const draft = refused?.draft ?? own.draft;
  const full = joinImportBlock(draft, block?.raw);
  // The person can write on while a save is under way, and it is the latest text that is kept.
  const latest = useRef(draft);
  useEffect(() => {
    latest.current = draft;
  }, [draft]);

  function setDraft(next: SetStateAction<string>) {
    const held = refusedDrafts.get(id);
    if (held) setRefused(id, { ...held, draft: typeof next === 'function' ? next(held.draft) : next });
    else setOwn((o) => ({ ...o, draft: typeof next === 'function' ? next(o.draft) : next }));
  }

  async function send(ifVersion: number) {
    try {
      const saved = await mutateAsync({
        path: { workspace, key: issue.key },
        body: full ? { description: full, ifVersion } : { clear: ['description'], ifVersion },
      });
      setOwn({ draft: latest.current, text: draft, version: saved.version });
      setRefused(id, null);
      return saved.version;
    } catch (error) {
      const { code, descriptionChange } = (error ?? {}) as { code?: string; descriptionChange?: DescriptionChange };
      if (code === 'description_changed' && descriptionChange) {
        setRefused(id, { draft: latest.current, conflict: descriptionChange });
        if (!section.current) toast.error(t('errors.descriptionChanged', { key: issue.key }));
      }
      return undefined;
    }
  }

  function save(ifVersion = own.version) {
    // A second save before the first has answered builds on the version the first one leaves.
    const before = pending.current;
    const run = before ? before.then((left) => send(Math.max(left ?? 0, ifVersion))) : send(ifVersion);
    pending.current = run;
    void run.then(() => {
      if (pending.current === run) pending.current = null;
    });
  }

  return {
    draft,
    setDraft,
    conflict: refused?.conflict ?? null,
    unsaved: full !== (issue.description ?? ''),
    save: () => save(),
    /** Saves the draft over the change `conflict` describes. */
    keepMine: () => refused && save(refused.conflict.version),
    dropMine: () => {
      setOwn({ draft: remote, text: remote, version: issue.version });
      setRefused(id, null);
    },
  };
}
