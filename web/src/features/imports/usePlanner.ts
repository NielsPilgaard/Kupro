import { useCallback, useEffect, useRef, useState } from 'react';
import type { ImportMapping, ImportPlan, ImportRunResponse } from '../../api/gen/types.gen';
import { getImportRun, planImport, setImportMapping } from '../../api/gen/sdk.gen';

export interface PlannerState {
  plan?: ImportPlan;
  /** The plan before the last edit, for the rail's change column. */
  previous?: ImportPlan;
  planning: boolean;
  /** The dry run in progress, as last polled: its state and how far its source read got (task 061 B5). */
  run?: ImportRunResponse;
  error?: string;
  savedAt?: number;
  /** Which request the plan answers, and the newest one asked for: equal means the plan shows the current mapping. */
  planRev: number;
  askedRev: number;
}

const POLL_MS = 1000;
const DEBOUNCE_MS = 600;
const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));

const saves = new Map<string, Promise<unknown>>();

// The last edit per import, whichever wizard made it. By identity: an older save with equal content is not this edit.
const newest = new Map<string, ImportMapping>();

/** One save at a time per import, in the order asked, also after the wizard that asked is gone: the newest edit wins. */
export function saveMapping(path: { workspace: string; id: string }, mapping: ImportMapping): Promise<unknown> {
  const key = `${path.workspace}/${path.id}`;
  const turn = (saves.get(key) ?? Promise.resolve()).catch(() => {}).then(() => setImportMapping({ path, body: mapping, throwOnError: true }));
  saves.set(key, turn);
  const done = () => {
    if (saves.get(key) === turn) saves.delete(key);
  };
  turn.then(done, done);
  return turn;
}

/**
 * The live dry run behind the wizard's rail: each edit saves the mapping as a draft, then plans over the stored
 * snapshot (ADR-019 Pipeline). Edits during a run queue up; only the newest mapping is saved and planned next. An edit
 * still waiting when the owner leaves the page is saved on the way out. `onSaved` (stable) hears when the server
 * has accepted the newest edit; an older save finishing says nothing about it.
 */
export function usePlanner(workspace: string, importId: string | undefined, onSaved?: (mapping: ImportMapping) => void) {
  const [state, setState] = useState<PlannerState>({ planning: false, planRev: 0, askedRev: 0 });
  const pending = useRef<{ mapping: ImportMapping | null; rev: number; plan: boolean } | null>(null);
  // A mapping whose save failed: Retry saves it again unless a newer edit replaced it.
  const unsaved = useRef<ImportMapping | null>(null);
  const rev = useRef(0);
  const busy = useRef(false);
  const timer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);
  const alive = useRef(true);
  const key = `${workspace}/${importId}`;

  const accepted = useCallback(
    (mapping: ImportMapping) => {
      if (newest.get(key) !== mapping) return;
      newest.delete(key);
      onSaved?.(mapping);
    },
    [key, onSaved],
  );

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
      clearTimeout(timer.current);
      const left = pending.current?.mapping;
      pending.current = null;
      if (left && importId)
        saveMapping({ workspace, id: importId }, left).then(
          () => accepted(left),
          () => {},
        );
    };
  }, [workspace, importId, accepted]);

  const loop = useCallback(async () => {
    if (busy.current || !importId) return;
    busy.current = true;
    const path = { workspace, id: importId };
    try {
      while (pending.current && alive.current) {
        const { mapping, rev: asked, plan: wanted } = pending.current;
        pending.current = null;
        if (wanted) setState((s) => ({ ...s, planning: true, error: undefined }));
        if (mapping) {
          unsaved.current = mapping;
          await saveMapping(path, mapping);
          accepted(mapping);
          if (unsaved.current === mapping) unsaved.current = null;
          setState((s) => ({ ...s, savedAt: Date.now() }));
        }

        if (!wanted) continue;

        // Runs queue behind each other, so a refusal (no mapping, import closed) is final: show it, don't retry.
        const queued = await planImport({ path });
        if (!queued.data) throw new Error((queued.error as { detail?: string } | undefined)?.detail ?? `HTTP ${queued.response?.status}`);

        let detail = (await getImportRun({ path: { ...path, runId: queued.data.id }, throwOnError: true })).data;
        while ((detail.run.state === 'queued' || detail.run.state === 'running') && alive.current) {
          const running = detail.run;
          setState((s) => ({ ...s, run: running }));
          await sleep(POLL_MS);
          detail = (await getImportRun({ path: { ...path, runId: queued.data.id }, throwOnError: true })).data;
        }

        const plan = detail.plan ?? undefined;
        const failed = detail.run.state === 'failed';
        setState((s) => ({
          ...s,
          plan: plan ?? s.plan,
          previous: plan ? s.plan : s.previous,
          planRev: plan && !failed ? asked : s.planRev,
          planning: !!pending.current?.plan,
          run: undefined,
          error: failed ? (detail.run.error ?? 'failed') : undefined,
        }));
      }
    } catch (e) {
      setState((s) => ({ ...s, planning: false, run: undefined, error: e instanceof Error ? e.message : String((e as { detail?: string })?.detail ?? e) }));
    } finally {
      busy.current = false;
      // An edit that arrived while the last request failed still deserves a plan.
      if (pending.current && alive.current) timer.current = setTimeout(() => void loop(), DEBOUNCE_MS);
    }
  }, [workspace, importId, accepted]);

  /** Save this mapping (or just re-plan with null) after a short pause; the newest call wins. */
  const request = useCallback(
    (mapping: ImportMapping | null, delay = DEBOUNCE_MS) => {
      if (mapping) {
        unsaved.current = null;
        newest.set(key, mapping);
      }
      const keep = pending.current?.mapping ?? unsaved.current;
      rev.current += 1;
      pending.current = { mapping: mapping ?? keep ?? null, rev: rev.current, plan: true };
      setState((s) => ({ ...s, askedRev: rev.current }));
      clearTimeout(timer.current);
      timer.current = setTimeout(() => void loop(), delay);
    },
    [key, loop],
  );

  /** Save this mapping without a new plan: it changed only where the owner is in setup. A plan already waiting keeps its place. */
  const save = useCallback(
    (mapping: ImportMapping) => {
      unsaved.current = null;
      newest.set(key, mapping);
      const waiting = pending.current;
      pending.current = { mapping, rev: waiting?.rev ?? rev.current, plan: waiting?.plan ?? false };
      if (waiting) return;
      clearTimeout(timer.current);
      timer.current = setTimeout(() => void loop(), 0);
    },
    [key, loop],
  );

  /** The plan answers the newest request and nothing is in flight or failed: safe to commit. */
  const current = !!state.plan && state.planRev === state.askedRev && !state.planning && !state.error;

  return { ...state, current, request, save };
}
