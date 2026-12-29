import { hashKey, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate, useParams, useSearch } from '@tanstack/react-router';
import { ArrowRight } from 'lucide-react';
import { useCallback, useEffect, useRef, useState, type ReactNode, type RefObject } from 'react';
import type { TFunction } from 'i18next';
import { useTranslation } from 'react-i18next';
import {
  describeImportSourceOptions,
  describeImportSourceQueryKey,
  getImportCsvPreviewOptions,
  getImportCsvPreviewQueryKey,
  getImportMappingOptions,
  getImportOptions,
  getImportQueryKey,
  getImportRunOptions,
  getTrelloAuthorizeLinkOptions,
  listImportRunsOptions,
  listImportsOptions,
  listImportsQueryKey,
  listMembersOptions,
  listProjectsOptions,
  listProjectsQueryKey,
  replaceImportTokenMutation,
  setImportAutoSyncMutation,
} from '../../api/gen/@tanstack/react-query.gen';
import { createImport, getImportMapping, runImport, uploadImportSource } from '../../api/gen/sdk.gen';
import type { CsvColumns, ImportMapping, ImportPlan, ImportRunResponse, ImportUpload } from '../../api/gen/types.gen';
import { Topbar } from '../../app/AppShell';
import { CopyText } from '../../components/CopyText';
import { useToast } from '../../components/Toasts';
import { Button, Kbd } from '../../components/ui';
import { installCommands, itSetupUrl, localImportCommands, shellHere } from '../../lib/cli';
import { useDateTime, useHours } from '../../lib/format';
import { useShortcuts } from '../../lib/shortcuts';
import { DeleteImport, UndoImportLink } from './EndImport';
import { Chip, OkLine, Phases, ProgressBar, ProjectSummary, SourceMark, WarnLine } from './parts';
import { control, sourceOf, sources, useImportName, useSourceName, type ConnectKind, type FileKind, type SourceInfo, type SourceKind, type UrlKind } from './sources';
import {
  ColumnsStep,
  CsvColumnsTable,
  EffortStep,
  FieldsStep,
  HierarchyStep,
  PeopleStep,
  ProjectsStep,
  ReviewStep,
  StatesStep,
  StepHead,
  TypesStep,
  type StepProps,
} from './steps';
import { saveMapping, usePlanner } from './usePlanner';
import {
  blockerOf,
  decisionsOf,
  delta,
  formatBytes,
  furthest,
  mergeProposal,
  openDecisions,
  peopleCounts,
  phaseOf,
  runPhases,
  stepStatus,
  stepToOpen,
  stepsFor,
  type Blocker,
  type Decisions,
  type StepId,
  type StepStatus,
} from './wizard';

export interface WizardSearch {
  step?: StepId;
  run?: string;
  total?: number;
  first?: boolean;
}

/** Calls `onSize` with the element once it is there and whenever its size changes. */
function useSize(ref: RefObject<HTMLElement | null>, onSize: (el: HTMLElement) => void) {
  useEffect(() => {
    if (!ref.current || typeof ResizeObserver === 'undefined') return;
    const el = ref.current;
    const observer = new ResizeObserver(() => onSize(el));
    observer.observe(el);
    return () => observer.disconnect();
  }, [ref, onSize]);
}

/** Toasts, the feedback button and the thumb voice button clear the footer at its real height: narrow, its message takes rows of its own. */
const clearFooter = (footer: HTMLElement) => document.documentElement.style.setProperty('--bar-clear', `calc(${footer.offsetHeight}px + 1rem)`);

/** Scrolls the stepper so the current step is in the middle, as far as the row allows. */
function centreStep(row: HTMLElement) {
  const pill = row.querySelector<HTMLElement>('[aria-current=step]');
  if (pill) row.scrollLeft = pill.offsetLeft - (row.clientWidth - pill.offsetWidth) / 2;
}

/** Main column plus live rail. They stack on the width the wizard has, not the screen's: the sidebar takes its share first. */
function SplitPane({ children }: { children: ReactNode }) {
  return (
    <div className="@container/wizard flex min-h-0 flex-1 flex-col">
      <div className="grid min-h-0 flex-1 grid-cols-[minmax(0,1fr)_340px] @max-[960px]/wizard:auto-rows-max @max-[960px]/wizard:grid-cols-1 @max-[960px]/wizard:overflow-auto">
        {children}
      </div>
    </div>
  );
}
const railPane = 'flex flex-col gap-3.5 overflow-auto border-l border-line bg-panel p-4 @max-[960px]/wizard:border-t @max-[960px]/wizard:border-l-0';

/**
 * `/w/:ws/imports/new` and `/w/:ws/imports/:id/setup` (task 023, prototype 11): guided steps on the left, the live
 * dry run in the rail. `?run=` shows a commit's progress and result instead.
 */
export function ImportWizardPage() {
  const { workspace, importId } = useParams({ strict: false }) as { workspace: string; importId?: string };
  const search = useSearch({ strict: false }) as WizardSearch;
  if (importId && search.run) return <RunView workspace={workspace} importId={importId} runId={search.run} total={search.total} first={!!search.first} />;
  return <Wizard key={importId ?? 'new'} workspace={workspace} importId={importId} step={search.step} />;
}

function Wizard({ workspace, importId, step: wanted }: { workspace: string; importId?: string; step?: StepId }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const qc = useQueryClient();
  const toast = useToast();
  const sourceName = useSourceName();
  const path = { workspace, id: importId ?? '' };
  const enabled = !!importId;
  const { data: imp } = useQuery({ ...getImportOptions({ path }), enabled });
  const described = useQuery({ ...describeImportSourceOptions({ path }), enabled, staleTime: Infinity, retry: false });
  // A CSV's rows, encoding and samples: the upload answers with them, a reload reads them again.
  const { data: csvPreview } = useQuery({ ...getImportCsvPreviewOptions({ path }), enabled: described.isSuccess && imp?.sourceKind === 'csv', staleTime: Infinity });
  const mappingQuery = useQuery({ ...getImportMappingOptions({ path }), enabled: enabled && described.isSuccess, staleTime: Infinity });
  const { data: runs } = useQuery({ ...listImportRunsOptions({ path }), enabled });
  const { data: members = [] } = useQuery(listMembersOptions({ path: { workspace } }));
  const { data: projects = [] } = useQuery(listProjectsOptions({ path: { workspace } }));
  // The cached mapping counts as saved only once the server has it; an older save says nothing about a newer edit.
  const onSaved = useCallback(
    (saved: ImportMapping) =>
      qc.setQueryData(getImportMappingOptions({ path: { workspace, id: importId ?? '' } }).queryKey, (old) =>
        old && hashKey([old.mapping]) === hashKey([saved]) ? { ...old, saved: true } : old,
      ),
    [qc, workspace, importId],
  );
  const planner = usePlanner(workspace, importId, onSaved);

  const [draft, setDraft] = useState<ImportMapping>();
  const mapping = draft ?? mappingQuery.data?.mapping;
  const hadCommit = !!runs?.some((r) => r.kind === 'commit' && r.state === 'succeeded');
  const decided = decisionsOf(mapping, hadCommit);
  const connected = described.isSuccess;
  const plan = planner.plan;
  const steps = stepsFor(plan, described.data);
  // A setup left half-way opens where it was left, on any machine. Changing a finished one starts from the top.
  const step = stepToOpen(steps, { wanted, saved: hadCommit ? null : mapping?.setup?.step, connected, failed: described.isError });
  const index = steps.indexOf(step);
  // Going back keeps the ticks on the steps already done.
  const [reached, setReached] = useState<StepId>(step);
  if (furthest(reached, step) !== reached) setReached(step);
  const ctx = { connected, mapping, plan, decided, description: described.data };
  const open = openDecisions(steps, ctx);
  const blocker = blockerOf(step, ctx);
  const [nudge, setNudge] = useState(0);

  // The first plan: once the mapping is known, dry-run it. A proposal is saved as the draft first: plans read the saved mapping.
  const planned = useRef(false);
  const request = planner.request;
  useEffect(() => {
    if (!mappingQuery.data || planned.current) return;
    planned.current = true;
    request(mappingQuery.data.saved ? null : mappingQuery.data.mapping, 0);
  }, [mappingQuery.data, request]);

  // The cache too: leaving the wizard and coming back must open this mapping, not save the cached proposal over it.
  // Not saved yet: if the save fails, coming back tries again.
  const keep = (next: ImportMapping) => {
    setDraft(next);
    qc.setQueryData(getImportMappingOptions({ path }).queryKey, { mapping: next, saved: false });
  };
  const update: StepProps['update'] = (fn, decisions) => {
    if (!mapping) return;
    const next = { ...fn(mapping), setup: { ...mapping.setup, step, ...decisions } };
    const was = blockerOf(step, ctx);
    keep(next);
    planner.request(next);
    if (was && !blockerOf(step, { ...ctx, mapping: next, decided: decisionsOf(next, hadCommit) })) setNudge((n) => n + 1);
  };

  // Source step, before the import exists.
  const [kind, setKind] = useState<string>(imp?.sourceKind ?? 'azure-devops');
  const [form, setForm] = useState({ url: '', email: '', token: '', file: null as File | null });
  const [csvColumns, setCsvColumns] = useState<CsvColumns>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string>();

  const kindNow = imp?.sourceKind ?? kind;
  // Kupro reads this source itself, and the last try failed.
  const broken = described.isError && !!imp && !sourceOf(kindNow)?.file;

  const connect = async () => {
    const source = sourceOf(kind)!;
    setBusy(true);
    setError(undefined);
    try {
      const token = source.file ? undefined : tokenOf(kind, form);
      const created = await createImport({ path: { workspace }, body: { sourceKind: kind, baseUrl: form.url.trim() || null, token: token || null } });
      if (!created.data) throw created.error;
      const id = created.data.id;
      void qc.invalidateQueries({ queryKey: listImportsQueryKey({ path: { workspace } }) });
      if (source.file && form.file) {
        try {
          await upload(id, form.file);
        } catch (e) {
          // The import exists now: retry the upload on its own source step, not by creating another draft.
          toast.error(problemText(e) ?? t('imports.errors.failed'));
          void navigate({ to: '/w/$workspace/imports/$importId/setup', params: { workspace, importId: id }, search: { step: 'source' } });
          return;
        }
      }
      void navigate({
        to: '/w/$workspace/imports/$importId/setup',
        params: { workspace, importId: id },
        search: { step: kind === 'csv' ? 'source' : 'projects' },
      });
    } catch (e) {
      setError(problemText(e) ?? t('imports.errors.failed'));
    } finally {
      setBusy(false);
    }
  };

  // The source refused the token or didn't answer: try again, with a new token if one is given.
  const replaceToken = useMutation(replaceImportTokenMutation());
  const reconnect = async () => {
    setBusy(true);
    setError(undefined);
    try {
      const token = tokenOf(kindNow, form);
      if (token) await replaceToken.mutateAsync({ path, body: { token } });
      await described.refetch();
      void qc.invalidateQueries({ queryKey: getImportQueryKey({ path }) });
    } catch (e) {
      setError(problemText(e) ?? t('imports.errors.failed'));
    } finally {
      setBusy(false);
    }
  };

  const upload = async (id: string, file: File) => {
    const result = await uploadImportSource({
      path: { workspace, id },
      body: file as never,
      bodySerializer: null,
      headers: { 'Content-Type': file.type || 'application/octet-stream' },
    });
    if (!result.data) throw result.error;
    const done = result.data as ImportUpload;
    if (done.csv) qc.setQueryData(getImportCsvPreviewQueryKey({ path: { workspace, id } }), done.csv);
  };

  const reupload = async (file: File) => {
    if (!importId) return;
    setBusy(true);
    setError(undefined);
    try {
      await upload(importId, file);
      setDraft(undefined);
      setCsvColumns(undefined);
      planned.current = false;
      await qc.invalidateQueries({ queryKey: describeImportSourceQueryKey({ path }) });
      await qc.resetQueries({ queryKey: getImportMappingOptions({ path }).queryKey });
    } catch (e) {
      setError(problemText(e) ?? t('imports.errors.failed'));
    } finally {
      setBusy(false);
    }
  };

  // Leaving a CSV's source step with changed columns: save them, and re-propose types, states and people from them.
  const applyCsvColumns = async (target: StepId) => {
    if (!importId || !mapping || !csvColumns) return true;
    setBusy(true);
    try {
      await saveMapping(path, { ...mapping, csv: csvColumns });
      const proposed = (await getImportMapping({ path, query: { propose: true }, throwOnError: true })).data.mapping;
      const merged = { ...mergeProposal(mapping, proposed), setup: { ...mapping.setup, step: target } };
      keep(merged);
      setCsvColumns(undefined);
      planner.request(merged, 0);
      await qc.invalidateQueries({ queryKey: describeImportSourceQueryKey({ path }) });
      return true;
    } catch (e) {
      setError(problemText(e) ?? t('imports.errors.failed'));
      return false;
    } finally {
      setBusy(false);
    }
  };

  // Every way off the source step (footer, stepper, rail) saves changed CSV columns first.
  const leave = async (target: StepId) => {
    if (!connected && target !== 'source') return;
    if (step === 'source' && target !== 'source' && csvColumns && !(await applyCsvColumns(target))) return;
    // applyCsvColumns has just saved its own mapping, step included.
    if (mapping && target !== 'source' && !csvColumns) {
      const next = { ...mapping, setup: { ...mapping.setup, step: target } };
      keep(next);
      planner.save(next);
    }
    void navigate({ to: '.', search: { step: target }, replace: false });
  };
  const go = (target: StepId) => void leave(target);

  const start = async () => {
    // Commit only what the rail shows: a plan of the current mapping, not one still saving, planning or failed.
    if (!importId || open.length || !planner.current) return;
    setBusy(true);
    setError(undefined);
    try {
      if (draft) await saveMapping(path, draft);
      const run = await runImport({ path, throwOnError: true });
      void qc.invalidateQueries({ queryKey: listProjectsQueryKey({ path: { workspace } }) });
      // The cached mapping is the first proposal; the run view needs the saved one (its project keys).
      void qc.invalidateQueries({ queryKey: getImportMappingOptions({ path }).queryKey });
      void navigate({ to: '.', search: { run: run.data.id, total: plan?.create.count, first: !hadCommit || undefined } });
    } catch (e) {
      setError(problemText(e) ?? t('imports.errors.failed'));
    } finally {
      setBusy(false);
    }
  };

  const sourceReady = sourceOf(kind)?.file ? !!form.file : !!form.token.trim() && (sourceOf(kind)?.url !== 'required' || !!form.url.trim());

  const next = async () => {
    if (busy) return;
    // Before the import exists, the source blocker only clears by connecting.
    if (step === 'source' && !importId) return void (sourceReady && connect());
    if (broken) return void reconnect();
    if (blocker) return;
    if (step === 'review') return void start();
    const following = steps[index + 1];
    if (following) go(following);
  };

  useShortcuts({ 'mod+enter': () => void next() });

  // Focus the step heading on step change, so screen readers hear where they are.
  useEffect(() => {
    document.getElementById('step-heading')?.focus();
  }, [step]);

  const stepProps: StepProps | null =
    mapping && described.data
      ? { mapping, update, description: described.data, plan, members, projects, decided, go, steps, open }
      : null;
  const title = imp ? sourceName(imp.sourceKind) : t('importWizard.newFrom', { source: sourceName(kind) });

  let view: ReactNode;
  if (step === 'source') {
    view = connected ? (
      <ConnectedSource
        workspace={workspace}
        kind={kindNow}
        baseUrl={imp?.baseUrl}
        counts={described.data}
        busy={busy}
        onUpload={(f) => void reupload(f)}
        csv={
          kindNow === 'csv' && mapping?.csv ? (
            <CsvColumnsTable
              columns={csvColumns ?? mapping.csv}
              preview={csvPreview}
              onChange={setCsvColumns}
            />
          ) : null
        }
      />
    ) : broken ? (
      <Reconnect workspace={workspace} kind={kindNow} baseUrl={imp?.baseUrl} form={form} onForm={setForm} />
    ) : importId ? (
      <SourceUpload kind={kindNow} busy={busy} onFile={(f) => void reupload(f)} />
    ) : (
      <SourcePicker workspace={workspace} kind={kind} onKind={setKind} form={form} onForm={setForm} />
    );
  } else if (stepProps) {
    const Step = { projects: ProjectsStep, columns: ColumnsStep, hierarchy: HierarchyStep, types: TypesStep, states: StatesStep, people: PeopleStep, fields: FieldsStep, effort: EffortStep, review: ReviewStep }[step];
    view = <Step {...stepProps} />;
  } else {
    view = <p className="text-mute">{t('common.loading')}</p>;
  }

  return (
    <>
      <Topbar
        crumbs={[t('imports.title'), title]}
        actions={
          <>
            {planner.savedAt && (
              <span className="text-sm text-mute max-lg:sr-only" aria-live="polite">
                {t('importWizard.saved')}
              </span>
            )}
            {imp?.deletable && <DeleteImport workspace={workspace} imp={imp} compact onDeleted={() => void navigate({ to: '/w/$workspace/imports', params: { workspace } })} />}
          </>
        }
      />
      <SplitPane>
        <section aria-label={t('importWizard.setup')} className="@container/main flex min-h-0 min-w-0 flex-col">
          <Stepper steps={steps} current={step} status={(s) => stepStatus(s, { ...ctx, current: step, reached })} onGo={go} />
          <div data-sensitive data-clear-corner="" className="@container flex min-h-0 flex-1 flex-col gap-3.5 overflow-auto px-5 pt-4 pb-6 @max-[960px]/wizard:overflow-visible">
            {view}
            {(error || described.error) && step === 'source' && (
              <p role="alert" className="text-sm text-bad">
                {error ?? problemText(described.error)}
              </p>
            )}
            {error && step !== 'source' && (
              <p role="alert" className="text-sm text-bad">
                {error}
              </p>
            )}
          </div>
          <Footer
            steps={steps}
            index={index}
            blocker={blocker}
            plan={plan}
            planCurrent={planner.current}
            planError={planner.error}
            open={open}
            connected={connected || broken || sourceReady}
            fileSource={!!sourceOf(kindNow)?.file}
            hadCommit={hadCommit}
            busy={busy}
            nudge={nudge}
            onBack={() => index > 0 && go(steps[index - 1]!)}
            onNext={() => void next()}
            onGo={go}
          />
        </section>
        <Rail steps={steps} step={step} connected={connected} planner={planner} mapping={mapping} decided={decided} open={open} onGo={go} />
      </SplitPane>
    </>
  );
}

/** Jira Cloud signs in with the account's email and the token together. */
function tokenOf(kind: string, form: { email: string; token: string }) {
  const token = form.token.trim();
  return token && sourceOf(kind)?.email && form.email.trim() ? `${form.email.trim()}:${token}` : token;
}

function problemText(e: unknown): string | undefined {
  const p = e as { detail?: string; title?: string; message?: string } | null | undefined;
  return p?.detail ?? p?.title ?? p?.message ?? undefined;
}

/** Numbered pills joined by rules; scrolls sideways, never wraps (design guide: stepper). */
function Stepper({ steps, current, status, onGo }: { steps: StepId[]; current: StepId; status(s: StepId): StepStatus; onGo(s: StepId): void }) {
  const { t } = useTranslation();
  // The row scrolls sideways when it doesn't fit: keep the current step in the middle of it.
  const nav = useRef<HTMLElement>(null);
  useEffect(() => {
    if (nav.current) centreStep(nav.current);
  }, [current, steps.length]);
  useSize(nav, centreStep);
  return (
    <nav ref={nav} aria-label={t('importWizard.stepsLabel')} className="relative shrink-0 overflow-x-auto border-b border-line bg-bg px-4 py-2 @max-[1000px]/main:px-2.5">
      <ol className="flex w-max items-center">
        {steps.map((s, i) => {
          const st = status(s);
          const isCurrent = s === current;
          const prev = i > 0 ? status(steps[i - 1]!) : null;
          const number = isCurrent ? i + 1 : st === 'done' ? '✓' : st === 'attn' ? '!' : i + 1;
          const circle = isCurrent
            ? 'border-acc bg-acc text-on-acc'
            : st === 'done'
              ? 'border-ok text-ok'
              : st === 'attn'
                ? 'border-warn bg-warn/18 text-ink'
                : 'border-line';
          return (
            <li key={s} className="flex shrink-0 items-center">
              {i > 0 && <span aria-hidden="true" className={`mx-0.5 h-px w-3.5 @max-[1000px]/main:w-1 ${prev === 'done' ? 'bg-ok' : 'bg-line'}`} />}
              <button
                type="button"
                disabled={st === 'locked'}
                aria-current={isCurrent ? 'step' : undefined}
                aria-label={`${t('importWizard.stepLabel', { n: i + 1, label: t(`importWizard.steps.${s}`) })}${st === 'locked' ? '' : st === 'done' ? t('importWizard.stepDone') : st === 'attn' ? t('importWizard.stepAttn') : ''}`}
                onClick={() => onGo(s)}
                className={`inline-flex h-7 items-center gap-1.5 rounded-full pr-2.5 pl-1 whitespace-nowrap @max-[1000px]/main:pr-1.5 hover:enabled:bg-sel hover:enabled:text-ink disabled:opacity-55 ${isCurrent ? 'bg-sel font-semibold text-ink' : st === 'done' || st === 'attn' ? 'text-ink' : 'text-mute'}`}
              >
                <span aria-hidden="true" className={`inline-flex size-5 shrink-0 items-center justify-center rounded-full border-[1.5px] font-mono text-xs font-semibold ${circle}`}>
                  {number}
                </span>
                {t(`importWizard.steps.${s}`)}
              </button>
            </li>
          );
        })}
      </ol>
    </nav>
  );
}

function blockerText(t: TFunction, blocker: Blocker, plan?: ImportPlan) {
  if (blocker === 'projectKeys') return t('importWizard.blocked.projectKeys', { keys: plan?.projectKeysTaken?.join(', ') });
  if (blocker === 'projectsMissing') return t('importWizard.blocked.projectsMissing', { keys: plan?.projectsMissing?.join(', ') });
  return t(`importWizard.blocked.${blocker}`);
}

/** Back, what comes next or why not, and the one primary named after where it goes (design guide: step footer). */
function Footer(props: {
  steps: StepId[];
  index: number;
  blocker: Blocker | null;
  plan?: ImportPlan;
  planCurrent: boolean;
  planError?: string;
  open: StepId[];
  connected: boolean;
  fileSource: boolean;
  hadCommit: boolean;
  busy: boolean;
  nudge: number;
  onBack(): void;
  onNext(): void;
  onGo(s: StepId): void;
}) {
  const { t, i18n } = useTranslation();
  const { steps, index, blocker, plan, open } = props;
  const bar = useRef<HTMLDivElement>(null);
  useSize(bar, clearFooter);
  useEffect(() => () => void document.documentElement.style.removeProperty('--bar-clear'), []);
  const step = steps[index]!;
  const nextStep = steps[index + 1];
  const last = step === 'review';
  const number = new Intl.NumberFormat(i18n.language);
  let label: string;
  let message: ReactNode;
  let disabled = props.busy;
  // Task 061 B6: a decision still to make is the next step (accent); only a real blocker or a failed plan warns.
  let tone: 'todo' | 'warn' | null;
  if (step === 'source' && blocker) {
    label = t(props.fileSource ? 'importWizard.uploadContinue' : 'importWizard.connectContinue');
    disabled ||= !props.connected;
    tone = props.connected ? null : 'todo';
    message = props.connected ? <NextLine step={nextStep} /> : <TodoLine>{t('importWizard.blocked.source')}</TodoLine>;
  } else if (last) {
    label = props.hadCommit ? t('importWizard.runAgain') : t('importWizard.importN', { count: plan?.create.count ?? 0, n: number.format(plan?.create.count ?? 0) });
    disabled ||= open.length > 0 || !props.planCurrent;
    // Taken or missing project keys warn here as on the Projects step.
    const keysWrong = !!(plan?.projectKeysTaken?.length || plan?.projectsMissing?.length);
    const OpenLine = keysWrong ? WarnLine : TodoLine;
    tone = props.planError || (open.length > 0 && keysWrong) ? 'warn' : open.length > 0 ? 'todo' : null;
    message = props.planError ? (
      <WarnLine>{t('importRail.failed', { error: props.planError })}</WarnLine>
    ) : open.length ? (
      <OpenLine>
        {t('importWizard.decisionsLeft', { count: open.length })}{' '}
        {open.map((s, i) => (
          <span key={s}>
            {i > 0 && ', '}
            <button type="button" className="underline decoration-line underline-offset-3" onClick={() => props.onGo(s)}>
              {t(`importWizard.steps.${s}`)}
            </button>
          </span>
        ))}
      </OpenLine>
    ) : !props.planCurrent ? (
      <span className="text-sm text-mute">{t('importRail.planning')}</span>
    ) : (
      <OkLine>{t('importWizard.ready')}</OkLine>
    );
  } else {
    label = t('importWizard.continueTo', { label: t(`importWizard.steps.${nextStep ?? step}`) });
    disabled ||= !!blocker;
    tone = !blocker ? null : blocker === 'projectKeys' || blocker === 'projectsMissing' ? 'warn' : 'todo';
    // Two rows at most, however many keys conflict: the Projects step lists them all, and a taller bar would push the thumb voice button off screen.
    const said = blocker ? blockerText(t, blocker, plan) : '';
    const text = (
      <span title={said} className="line-clamp-2">
        {said}
      </span>
    );
    message = tone === 'warn' ? <WarnLine>{text}</WarnLine> : tone === 'todo' ? <TodoLine>{text}</TodoLine> : <NextLine step={nextStep} />;
  }

  return (
    <div
      ref={bar}
      data-bottom-bar=""
      className={`relative flex shrink-0 flex-wrap items-center gap-x-3 gap-y-2.5 border-t px-5 @max-[960px]/wizard:sticky @max-[960px]/wizard:bottom-0 @max-[960px]/wizard:z-[2] @max-[600px]/main:py-3 ${tone === 'warn' ? 'border-warn bg-panel bg-linear-to-r from-warn/14 to-warn/14 py-4' : tone === 'todo' ? 'border-acc bg-panel bg-linear-to-r from-acc/10 to-acc/10 py-4' : 'border-line bg-panel py-3'}`}
    >
      <div aria-hidden="true" className="absolute inset-x-0 -top-px h-0.5">
        <i className="block h-full bg-acc transition-[width] duration-[var(--dur-2)]" style={{ width: `${(index / steps.length) * 100}%` }} />
      </div>
      <Button onClick={props.onBack} disabled={index === 0}>
        {t('importWizard.back')}
      </Button>
      <div className="flex min-w-0 flex-1 flex-col gap-0.5 @max-[600px]/main:order-first @max-[600px]/main:basis-full">
        <span className="text-xs text-mute">{t('importWizard.stepOf', { n: index + 1, total: steps.length, label: t(`importWizard.steps.${step}`) })}</span>
        <span data-sensitive={!!tone || undefined} className={`min-w-0 ${tone ? 'text-md font-semibold' : 'text-sm'}`}>{message}</span>
      </div>
      <span className="text-xs text-mute @max-[600px]/main:hidden">
        <Kbd>Ctrl</Kbd> <Kbd>Enter</Kbd>
      </span>
      <Button key={props.nudge} variant="primary" className={`ml-auto h-[34px] px-4 ${props.nudge ? 'nudge' : ''}`} disabled={disabled} onClick={props.onNext}>
        {label}
        {!last && <ArrowRight size={14} strokeWidth={1.5} aria-hidden="true" />}
      </Button>
    </div>
  );
}

/** The first dry run reads the whole source, which takes a while: its phase and how many items are in (task 061 B5). */
function DryRunProgress({ run }: { run?: ImportRunResponse }) {
  const { t, i18n } = useTranslation();
  const phases = (['read', 'plan'] as const).map((p) => ({ id: p, label: t(`importRail.phases.${p}`) }));
  const current = run?.counts?.readFinished ? 1 : 0;
  const read = run?.counts?.read ?? 0;
  return (
    <div className="flex flex-col gap-2 rounded-r2 border border-line p-3 text-sm">
      <div className="flex items-center gap-2">
        <b className="flex-1">{run?.state === 'queued' ? t('importRun.queued') : phases[current]!.label}</b>
        {read > 0 && (
          <span className="shrink-0 text-mute tabular-nums">
            {t('importRail.itemsRead', { count: read, n: new Intl.NumberFormat(i18n.language).format(read) })}
          </span>
        )}
      </div>
      <ProgressBar value={current / phases.length} />
      <Phases phases={phases} current={current} />
    </div>
  );
}

/** A decision the step still needs: what to do next, not a problem (task 061 B6). */
function TodoLine({ children }: { children: ReactNode }) {
  return (
    <span className="flex items-start gap-1.5 text-ink">
      <ArrowRight size={14} strokeWidth={2} aria-hidden="true" className="mt-0.5 shrink-0 text-acc" />
      <span className="min-w-0">{children}</span>
    </span>
  );
}

function NextLine({ step }: { step?: StepId }) {
  const { t } = useTranslation();
  if (!step) return null;
  return (
    // Narrow, the button under it already says where it goes.
    <span className="block truncate @max-[600px]/main:hidden">
      <b>{t('importWizard.next', { label: t(`importWizard.steps.${step}`) })}</b> <span className="text-mute">· {t(`importWizard.hints.${step}`)}</span>
    </span>
  );
}

type RowKey = 'create' | 'update' | 'projects' | 'skipped' | 'reparented' | 'promoted' | 'checklists' | 'placeholders' | 'invites' | 'labels' | 'sprints' | 'milestones' | 'effort' | 'comments' | 'attachments' | 'timeEntries';

/** The live dry run (design guide: split pane with live rail). */
function Rail(props: {
  steps: StepId[];
  step: StepId;
  connected: boolean;
  planner: ReturnType<typeof usePlanner>;
  mapping?: ImportMapping;
  decided: Decisions;
  open: StepId[];
  onGo(s: StepId): void;
}) {
  const { t, i18n } = useTranslation();
  const hours = useHours();
  const { plan, previous, planning, error } = props.planner;
  const number = new Intl.NumberFormat(i18n.language);
  const people = peopleCounts(props.mapping);
  const waitsOnFold = props.steps.includes('hierarchy') && !props.decided.fold;

  if (!props.connected) {
    return (
      <aside data-clear-corner="" aria-label={t('importRail.title')} className={railPane}>
        <h2 className="text-lg font-semibold">{t('importRail.title')}</h2>
        <p className="text-mute">{t('importRail.empty')}</p>
        <div className="flex flex-col gap-1 text-sm text-mute">
          <span>{t('importRail.then', { count: props.steps.length - 1 })}</span>
          {props.steps.slice(1).map((s, i) => (
            <span key={s}>
              {i + 2}. {t(`importWizard.steps.${s}`)}
            </span>
          ))}
        </div>
      </aside>
    );
  }

  const rows: [RowKey, number | undefined, number | undefined, string?][] = plan
    ? [
        ['create', plan.create.count, previous?.create.count],
        ...(plan.update.count ? [['update', plan.update.count, previous?.update.count] as [RowKey, number, number | undefined]] : []),
        // Which projects there will be is news only once Epics become some of them.
        ...(Object.keys(props.mapping?.epicProjects ?? {}).length
          ? [['projects', plan.effortByProject?.length ?? 0, previous?.effortByProject?.length] as [RowKey, number, number | undefined]]
          : []),
        ['skipped', plan.skippedByScope.count, previous?.skippedByScope.count],
        ['reparented', waitsOnFold ? undefined : plan.reparented.count, previous?.reparented.count],
        ['promoted', waitsOnFold ? undefined : plan.promoted.count, previous?.promoted.count],
        ['checklists', plan.foldedChecklists.count, previous?.foldedChecklists.count],
        ['placeholders', people.placeholders, undefined],
        ['invites', people.invites, undefined],
        ['labels', plan.labelsToCreate ?? 0, previous?.labelsToCreate],
        ['sprints', plan.sprintsToCreate ?? 0, previous?.sprintsToCreate],
        ...(plan.milestonesToCreate ? [['milestones', plan.milestonesToCreate, previous?.milestonesToCreate] as [RowKey, number, number | undefined]] : []),
        ['effort', plan.effortHours, previous?.effortHours, hours(plan.effortHours)],
        ['comments', plan.comments, previous?.comments],
        ['attachments', plan.attachments, previous?.attachments, `${number.format(plan.attachments)} · ${formatBytes(plan.attachmentBytes, i18n.language)}`],
        ...(plan.worklogs ? [['timeEntries', plan.worklogs, previous?.worklogs] as [RowKey, number, number | undefined]] : []),
      ]
    : [];

  return (
    <aside
      data-clear-corner=""
      aria-label={t('importRail.title')}
      aria-live="polite"
      className={railPane}
    >
      <div className="flex items-center gap-2">
        <h2 className="flex-1 text-lg font-semibold">{t('importRail.title')}</h2>
        {planning && <Chip tone="acc">{t('importRail.planning')}</Chip>}
      </div>
      <span className="text-xs text-mute">{t('importRail.lede')}</span>
      {props.open.length > 0 ? (
        <div className="flex flex-col gap-1.5 rounded-r2 border border-[color-mix(in_srgb,var(--warn)_45%,var(--line))] bg-[color-mix(in_srgb,var(--warn)_8%,var(--panel))] px-3 py-2.5">
          <span className="text-sm font-semibold">{t('importRail.needsYou')}</span>
          {props.open.map((s) => (
            <button key={s} type="button" className="text-left text-sm underline decoration-line underline-offset-3" onClick={() => props.onGo(s)}>
              {t(`importRail.decision.${s as 'projects' | 'columns' | 'hierarchy' | 'effort'}`)}
            </button>
          ))}
        </div>
      ) : (
        <OkLine className="text-sm">{t('importRail.noOpen')}</OkLine>
      )}
      {error && (
        <div role="alert" data-sensitive className="flex flex-col gap-1.5 text-sm">
          <WarnLine>{t('importRail.failed', { error })}</WarnLine>
          <Button className="self-start" onClick={() => props.planner.request(null, 0)}>
            {t('common.retry')}
          </Button>
        </div>
      )}
      {!plan && !error && <DryRunProgress run={props.planner.run} />}
      {plan && (
        <div className={`grid grid-cols-[1fr_auto_auto] items-center gap-x-2.5 gap-y-1.5 ${planning ? 'opacity-60' : ''}`}>
          {rows.map(([key, value, before, shown]) => {
            const d = value === undefined ? null : delta(value, before);
            return (
              <span key={key} className="contents">
                <span>{t(`importRail.rows.${key}`)}</span>
                <span className="text-right font-mono tabular-nums">{value === undefined ? '—' : (shown ?? number.format(value))}</span>
                <span className="min-w-[46px] text-right font-mono text-xs text-acc-ink">{d === null ? '' : `${d > 0 ? '+' : '−'}${number.format(Math.abs(d))}`}</span>
              </span>
            );
          })}
        </div>
      )}
      {props.step !== 'review' && (
        <Button className="self-start" onClick={() => props.onGo('review')}>
          {t('importRail.skipToReview')}
        </Button>
      )}
    </aside>
  );
}

/** Source cards (product marks; WIP ones blocked) and the connect form or drop zone for the picked one. */
function SourcePicker({
  workspace,
  kind,
  onKind,
  form,
  onForm,
}: {
  workspace: string;
  kind: string;
  onKind(k: string): void;
  form: ConnectFields;
  onForm(f: ConnectFields): void;
}) {
  const { t } = useTranslation();
  const source = sourceOf(kind)!;
  const name = t(`importSource.${kind as SourceKind}.name`);
  // The form can sit below the fold, under the drafts and cards: picking a source brings it into view.
  const connect = useRef<HTMLDivElement>(null);
  const [picks, setPicks] = useState(0);
  useEffect(() => {
    if (picks) connect.current?.scrollIntoView({ block: 'nearest' });
  }, [picks]);
  return (
    <>
      <StepHead title={t('importWizard.sourceTitle')} lede={t('importWizard.sourceLede')} />
      <Drafts workspace={workspace} />
      <div role="group" aria-label={t('importWizard.steps.source')} className="grid grid-cols-[repeat(auto-fill,minmax(220px,1fr))] gap-2">
        {sources.map((s) => (
          <button
            key={s.kind}
            type="button"
            aria-pressed={s.kind === kind}
            disabled={s.wip}
            title={s.wip ? t('imports.notYet') : undefined}
            onClick={() => {
              onKind(s.kind);
              setPicks((n) => n + 1);
            }}
            className="group flex min-w-0 items-center gap-2.5 rounded-r2 border border-line bg-panel p-2.5 text-left hover:enabled:border-acc-ink disabled:cursor-not-allowed disabled:border-dashed disabled:bg-sunk aria-pressed:border-acc-ink aria-pressed:bg-sel aria-pressed:shadow-[inset_0_0_0_1px_var(--acc-ink)]"
          >
            <span>
              <SourceMark kind={s.kind} />
            </span>
            <span className="flex min-w-0 flex-1 flex-col">
              <b className="truncate group-disabled:text-mute">{t(`importSource.${s.kind}.name`)}</b>
              <span className="truncate text-xs text-mute">{s.wip ? t('imports.notYet') : t(`importSource.${s.kind}.sub`)}</span>
            </span>
            {s.wip && <Chip tone="wip">{t('imports.wip')}</Chip>}
          </button>
        ))}
      </div>
      {/* The margin keeps it clear of the sticky footer. */}
      <div ref={connect} className="flex max-w-[580px] flex-col gap-3.5 rounded-r2 border border-line bg-panel p-4 @max-[960px]/wizard:scroll-mb-40">
        <div className="flex items-center gap-2">
          <SourceMark kind={kind} large />
          <div className="flex flex-col">
            <h2 className="text-lg font-semibold">{t(source.file ? 'importWizard.uploadFrom' : 'importWizard.connectTo', { source: name })}</h2>
            <span className="text-xs text-mute">{t(`importSource.${kind as SourceKind}.sub`)}</span>
          </div>
        </div>
        {source.file ? (
          <DropZone kind={kind} accept={source.file} file={form.file} onFile={(file) => onForm({ ...form, file })} />
        ) : (
          <ConnectForm workspace={workspace} source={source} form={form} onForm={onForm} />
        )}
      </div>
    </>
  );
}

/** Setups left half-way, from this machine or another: they live on the server, so starting over is rarely needed. */
function Drafts({ workspace }: { workspace: string }) {
  const { t } = useTranslation();
  const importName = useImportName();
  const date = useDateTime();
  const { data: imports = [] } = useQuery(listImportsOptions({ path: { workspace } }));
  const drafts = imports.filter((i) => i.state === 'active' && !i.committed);
  if (!drafts.length) return null;
  return (
    <section aria-labelledby="import-drafts" className="flex max-w-[580px] flex-col gap-2 rounded-r2 border border-line bg-panel p-4">
      <h2 id="import-drafts" className="text-md font-semibold">
        {t('importWizard.draftsTitle')}
      </h2>
      <p className="text-sm text-mute">{t('importWizard.draftsLede')}</p>
      <ul className="flex flex-col gap-1.5">
        {drafts.slice(0, 3).map((i) => (
          <li key={i.id} className="flex items-center gap-2.5">
            <SourceMark kind={i.sourceKind} />
            <span className="flex min-w-0 flex-1 flex-col">
              <b className="truncate">{importName(i)}</b>
              <span className="text-xs text-mute">{t('imports.started', { date: date(i.createdAt) })}</span>
            </span>
            <Link
              to="/w/$workspace/imports/$importId/setup"
              params={{ workspace, importId: i.id }}
              aria-label={t('importWizard.continueDraft', { name: importName(i) })}
              className="inline-flex h-6 shrink-0 items-center rounded-r1 border border-line bg-panel px-2 text-sm hover:bg-sel"
            >
              {t('imports.continueSetup')}
            </Link>
            {i.deletable && <DeleteImport workspace={workspace} imp={i} icon />}
          </li>
        ))}
      </ul>
      {drafts.length > 3 && (
        <Link to="/w/$workspace/imports" params={{ workspace }} className="self-start text-sm text-acc-ink underline">
          {t('importWizard.allDrafts', { n: drafts.length })}
        </Link>
      )}
    </section>
  );
}

/** The import exists but its source can't be read: a new token, or the same one again, without losing the setup. */
function Reconnect({ workspace, kind, baseUrl, form, onForm }: { workspace: string; kind: string; baseUrl?: string | null; form: ConnectFields; onForm(f: ConnectFields): void }) {
  const { t } = useTranslation();
  const source = sourceOf(kind);
  if (!source) return null;
  return (
    <>
      <StepHead title={t('importWizard.reconnectTitle', { source: t(`importSource.${source.kind}.name`) })} lede={t('importWizard.reconnectLede')} />
      <div className="flex max-w-[580px] flex-col gap-3.5 rounded-r2 border border-line bg-panel p-4">
        {baseUrl && <span className="truncate text-sm text-mute">{baseUrl.replace(/^https?:\/\//, '')}</span>}
        <ConnectForm workspace={workspace} source={source} form={{ ...form, url: baseUrl ?? '' }} onForm={onForm} fixedUrl />
      </div>
      <Link to="/w/$workspace/imports/new" params={{ workspace }} className="self-start text-sm text-acc-ink underline">
        {t('importWizard.otherSource')}
      </Link>
    </>
  );
}

type ConnectFields = { url: string; email: string; token: string; file: File | null };

/** Reading a source Kupro can't reach: why, then every command to paste. */
function LocalImport({ workspace, source, url, email }: { workspace: string; source: SourceInfo; url: string; email: string }) {
  const { t } = useTranslation();
  const shell = shellHere();
  return (
    <details className="text-sm">
      <summary className="cursor-pointer text-mute hover:text-ink">{t('importWizard.local.summary')}</summary>
      <div className="mt-2 flex flex-col gap-2">
        <p className="text-mute">{t('importWizard.local.why', { source: t(`importSource.${source.kind}.name`) })}</p>
        <span>{t('importWizard.local.install')}</span>
        <CopyText text={installCommands[shell]} />
        <span>{t('importWizard.local.run')}</span>
        <CopyText text={localImportCommands({ shell, origin: window.location.origin, workspace, kind: source.kind, url, email: source.email ? email : undefined })} />
        <p className="text-mute">{t('importWizard.local.after')}</p>
        <p className="text-mute">
          {t('importWizard.local.blocked')}{' '}
          <a className="text-acc-ink underline" href={itSetupUrl} target="_blank" rel="noreferrer">
            {t('importWizard.local.itSetup')}
          </a>
        </p>
      </div>
    </details>
  );
}

function ConnectForm({ workspace, source, form, onForm, fixedUrl }: { workspace: string; source: SourceInfo; form: ConnectFields; onForm(f: ConnectFields): void; fixedUrl?: boolean }) {
  const { t } = useTranslation();
  const field = 'flex flex-col gap-1';
  return (
    <>
      {source.url && !fixedUrl && (
        <label className={field}>
          <span className="text-sm font-semibold">{t('importWizard.url')}</span>
          <input className={control} type="url" required={source.url === 'required'} placeholder="https://" value={form.url} onChange={(e) => onForm({ ...form, url: e.target.value })} />
          <small className="text-sm text-mute">{t(`importSource.${source.kind as UrlKind}.urlHint`)}</small>
        </label>
      )}
      {source.email && (
        <label className={field}>
          <span className="text-sm font-semibold">{t('importWizard.email')}</span>
          <input className={control} type="email" autoComplete="off" value={form.email} onChange={(e) => onForm({ ...form, email: e.target.value })} />
          <small className="text-sm text-mute">{t('importWizard.emailHint')}</small>
        </label>
      )}
      <label className={field}>
        <span className="text-sm font-semibold">{t(`importSource.${source.kind as ConnectKind}.token`)}</span>
        <input className={control} type="password" autoComplete="off" value={form.token} onChange={(e) => onForm({ ...form, token: e.target.value })} />
        <small className="text-sm text-mute">{t('importWizard.tokenHint')}</small>
      </label>
      {source.authorize && <TrelloAuthorize workspace={workspace} />}
      {source.local && <LocalImport workspace={workspace} source={source} url={form.url} email={form.email} />}
    </>
  );
}

/** Trello tokens belong to Kupro's API key, so the token comes from Trello's authorize page (ADR-019 Source access). */
function TrelloAuthorize({ workspace }: { workspace: string }) {
  const { t } = useTranslation();
  const { data, isError } = useQuery({ ...getTrelloAuthorizeLinkOptions({ path: { workspace } }), staleTime: Infinity, retry: false });
  if (isError) return <span className="text-sm text-mute">{t('importWizard.trelloNoKey')}</span>;
  if (!data) return null;
  return (
    <span className="text-sm text-mute">
      <a className="text-acc-ink underline" href={data.url} target="_blank" rel="noreferrer">
        {t('importWizard.trelloAuthorize')}
      </a>{' '}
      {t('importWizard.trelloAuthorizeHint')}
    </span>
  );
}

function DropZone({ kind, accept, file, onFile }: { kind: string; accept: string; file: File | null; onFile(f: File): void }) {
  const { t, i18n } = useTranslation();
  const input = useRef<HTMLInputElement>(null);
  const [over, setOver] = useState(false);
  return (
    <div
      onDragOver={(e) => {
        e.preventDefault();
        setOver(true);
      }}
      onDragLeave={() => setOver(false)}
      onDrop={(e) => {
        e.preventDefault();
        setOver(false);
        const f = e.dataTransfer.files[0];
        if (f) onFile(f);
      }}
      className={`flex flex-col items-center gap-1 rounded-r2 border-[1.5px] border-dashed bg-sunk p-5 text-center text-mute ${over ? 'border-acc-ink' : 'border-line'}`}
    >
      <span>
        {t(`importWizard.drop.${kind as FileKind}`)}{' '}
        <Button className="h-6 px-2 text-sm" onClick={() => input.current?.click()}>
          {t('importWizard.choose')}
        </Button>
      </span>
      <input
        ref={input}
        type="file"
        accept={accept}
        hidden
        onChange={(e) => {
          const f = e.target.files?.[0];
          if (f) onFile(f);
        }}
      />
      {file ? (
        <span className="text-ink">{t('importWizard.chosen', { name: file.name, size: formatBytes(file.size, i18n.language) })}</span>
      ) : (
        <span className="text-xs">{t(`importWizard.dropHint.${kind as FileKind}`)}</span>
      )}
    </div>
  );
}

/** An upload import whose file hasn't arrived (or failed to read): pick one again. */
function SourceUpload({ kind, busy, onFile }: { kind: string; busy: boolean; onFile(f: File): void }) {
  const { t } = useTranslation();
  const source = sourceOf(kind);
  return (
    <>
      <StepHead title={t('importWizard.uploadFrom', { source: t(`importSource.${kind as SourceKind}.name`) })} />
      {source?.file ? <DropZone kind={kind} accept={source.file} file={null} onFile={onFile} /> : <p className="text-mute">{t('importWizard.noSource')}</p>}
      {busy && <p className="text-sm text-mute">{t('common.loading')}</p>}
    </>
  );
}

function ConnectedSource(props: {
  workspace: string;
  kind: string;
  baseUrl?: string | null;
  counts?: { projects?: unknown[]; people?: unknown[]; itemTypes?: unknown[] };
  busy: boolean;
  onUpload(f: File): void;
  csv: ReactNode;
}) {
  const { t } = useTranslation();
  const source = sourceOf(props.kind);
  const input = useRef<HTMLInputElement>(null);
  return (
    <>
      <StepHead title={t('importWizard.steps.source')} lede={t('importWizard.connectedLede')} />
      <div className="flex flex-wrap items-center gap-3 rounded-r2 border border-line bg-panel p-4">
        <SourceMark kind={props.kind} large />
        <div className="flex min-w-0 flex-[1_1_12rem] flex-col">
          <b className="truncate">
            {t(`importSource.${props.kind as SourceKind}.name`)}
            {props.baseUrl ? ` · ${props.baseUrl.replace(/^https?:\/\//, '')}` : ''}
          </b>
          <span className="text-xs text-mute">
            {t('importWizard.readSource', { projects: props.counts?.projects?.length ?? 0, people: props.counts?.people?.length ?? 0, types: props.counts?.itemTypes?.length ?? 0 })}
          </span>
        </div>
        {source?.file && (
          <>
            <Button className="h-6 px-2 text-sm" disabled={props.busy} onClick={() => input.current?.click()}>
              {t('importWizard.uploadAgain')}
            </Button>
            <input
              ref={input}
              type="file"
              accept={source.file}
              hidden
              onChange={(e) => {
                const f = e.target.files?.[0];
                if (f) props.onUpload(f);
              }}
            />
          </>
        )}
        <Link to="/w/$workspace/imports/new" params={{ workspace: props.workspace }} className="inline-flex h-6 items-center rounded-r1 border border-line bg-panel px-2 text-sm hover:bg-sel">
          {t('importWizard.changeSource')}
        </Link>
      </div>
      {props.csv}
    </>
  );
}

/** A commit in progress, then its result (prototype 11's run and finished screens). The tab can close. */
function RunView({ workspace, importId, runId, total, first }: { workspace: string; importId: string; runId: string; total?: number; first: boolean }) {
  const { t, i18n } = useTranslation();
  const navigate = useNavigate();
  const qc = useQueryClient();
  const sourceName = useSourceName();
  const path = { workspace, id: importId };
  const { data: imp } = useQuery(getImportOptions({ path }));
  const { data: detail } = useQuery({
    ...getImportRunOptions({ path: { ...path, runId } }),
    refetchInterval: (q) => (q.state.data && (q.state.data.run.state === 'queued' || q.state.data.run.state === 'running') ? 1500 : false),
  });
  const { data: mapping } = useQuery({ ...getImportMappingOptions({ path }), staleTime: Infinity });
  const { data: projects = [] } = useQuery(listProjectsOptions({ path: { workspace } }));
  const autoSync = useMutation({
    ...setImportAutoSyncMutation(),
    onSuccess: (i) => qc.setQueryData(getImportQueryKey({ path }), i),
  });
  const number = new Intl.NumberFormat(i18n.language);
  const run = detail?.run;
  const done = run?.state === 'succeeded';
  const failed = run?.state === 'failed';

  // A first run from a token import syncs hourly unless the owner unticks it (the finished screen's checkbox, on).
  // Applied once: `first` leaves the URL in the same step, so a reload or Back can't undo the owner's later choice.
  const switched = useRef(false);
  const mutateAutoSync = autoSync.mutate;
  useEffect(() => {
    if (!done || !first || switched.current || !imp) return;
    switched.current = true;
    if (imp.hasToken && !imp.autoSync) mutateAutoSync({ path: { workspace, id: importId }, body: { enabled: true } });
    void navigate({ to: '.', search: { run: runId, total }, replace: true });
  }, [done, first, imp, mutateAutoSync, importId, workspace, navigate, runId, total]);

  // The run made the projects: refresh the sidebar for every source, file or token.
  useEffect(() => {
    if (done) void qc.invalidateQueries({ queryKey: listProjectsQueryKey({ path: { workspace } }) });
  }, [done, qc, workspace]);

  // Whether it can be undone or deleted changes with how the run ended.
  useEffect(() => {
    if (done || failed) void qc.invalidateQueries({ queryKey: getImportQueryKey({ path: { workspace, id: importId } }) });
  }, [done, failed, qc, workspace, importId]);

  const issues = run?.counts?.issues ?? 0;
  const phase = run ? phaseOf(run) : 'read';
  const phases = runPhases.map((p) => ({ id: p, label: t(`importRun.phases.${p}`) }));
  const scope = mapping?.mapping.scope?.projects ?? [];
  const targetKeys = Object.entries(mapping?.mapping.projects ?? {})
    .filter(([id]) => scope.length === 0 || scope.includes(id))
    .map(([, p]) => p.key)
    .concat(Object.values(mapping?.mapping.epicProjects ?? {}).map((p) => p.key));
  const firstProject = projects.find((p) => targetKeys.includes(p.key));
  const placeholders = peopleCounts(mapping?.mapping).placeholders;

  const retry = async () => {
    const again = await runImport({ path, throwOnError: true });
    void navigate({ to: '.', search: { run: again.data.id, total, first } });
  };

  const progress = (
    <div className="flex max-w-[640px] flex-col gap-2 rounded-r2 border border-line bg-panel p-4">
      <div className="flex items-center gap-2">
        <b className="flex-1">{run?.state === 'queued' ? t('importRun.queued') : t(`importRun.phases.${phase}`)}</b>
        <span className="font-mono tabular-nums">{total ? `${number.format(issues)} / ${number.format(total)}` : number.format(issues)}</span>
      </div>
      <ProgressBar value={total ? issues / total : 0} />
      <Phases phases={phases} current={runPhases.indexOf(phase)} />
    </div>
  );

  return (
    <>
      <Topbar crumbs={[t('imports.title'), imp ? sourceName(imp.sourceKind) : '']} />
      <SplitPane>
        <section className="flex min-h-0 min-w-0 flex-col gap-3.5 overflow-auto px-5 pt-4 pb-6">
          {!done && !failed && (
            <>
              <StepHead title={t('importRun.title')} lede={t('importRun.lede')} />
              {progress}
            </>
          )}
          {failed && (
            <>
              <StepHead title={t('importRun.failedTitle')} lede={t('importRun.failedLede')} />
              {run?.error && <WarnLine>{run.error}</WarnLine>}
              <div className="flex flex-wrap gap-2">
                <Button variant="primary" onClick={() => void retry()}>
                  {t('common.retry')}
                </Button>
                <Link to="/w/$workspace/imports/$importId" params={{ workspace, importId }} className="inline-flex h-[var(--control)] items-center rounded-r1 border border-line bg-panel px-3 hover:bg-sel">
                  {t('importRun.open')}
                </Link>
                {imp?.deletable ? (
                  <DeleteImport workspace={workspace} imp={imp} onDeleted={() => void navigate({ to: '/w/$workspace/imports', params: { workspace } })} />
                ) : (
                  <UndoImportLink workspace={workspace} importId={importId} />
                )}
              </div>
            </>
          )}
          {done && (
            <>
              <StepHead title={t('importRun.doneTitle')} />
              <OkLine>
                {t('importRun.doneLine', {
                  issues: number.format(issues),
                  conflicts: number.format(run?.counts?.conflicts ?? 0),
                  placeholders: number.format(placeholders),
                })}
              </OkLine>
              {detail?.report?.projects && (
                <div className="max-w-[640px]">
                  <ProjectSummary projects={detail.report.projects} />
                </div>
              )}
              <div className="flex max-w-[640px] flex-col gap-3 rounded-r2 border border-line bg-panel p-4">
                <h2 className="text-lg font-semibold">{t('importRun.next')}</h2>
                <p>{t('importRun.nextText')}</p>
                {imp?.hasToken && (
                  <label className="flex items-center gap-2">
                    <input type="checkbox" checked={imp.autoSync} disabled={autoSync.isPending} onChange={(e) => autoSync.mutate({ path, body: { enabled: e.target.checked } })} />
                    {t('importRun.autoSync', { source: sourceName(imp.sourceKind) })}
                  </label>
                )}
                <div className="flex flex-wrap gap-2">
                  <Link
                    to="/w/$workspace/imports/$importId"
                    params={{ workspace, importId }}
                    className="inline-flex h-[var(--control)] items-center gap-2 rounded-r1 bg-acc px-3 font-semibold text-on-acc hover:brightness-110"
                  >
                    {t('importRun.open')}
                    <ArrowRight size={14} strokeWidth={1.5} aria-hidden="true" />
                  </Link>
                  {firstProject && (
                    <Link
                      to="/w/$workspace/p/$project"
                      params={{ workspace, project: firstProject.key }}
                      search={{ view: 'list' }}
                      data-sensitive
                      className="inline-flex h-[var(--control)] items-center rounded-r1 border border-line bg-panel px-3 hover:bg-sel"
                    >
                      {t('importRun.goTo', { name: firstProject.name })}
                    </Link>
                  )}
                  {imp && !imp.deletable && <UndoImportLink workspace={workspace} importId={importId} />}
                </div>
              </div>
            </>
          )}
        </section>
        <aside data-clear-corner="" aria-live="polite" className={railPane}>
          <h2 className="text-lg font-semibold">{done ? t('importRun.railDone') : failed ? t('importRun.failedTitle') : t('importRun.title')}</h2>
          <div className="flex items-center gap-2">
            <span className="flex-1 text-sm">{done ? t('importRun.doneTitle') : t(`importRun.phases.${phase}`)}</span>
            <span className="font-mono tabular-nums">{number.format(issues)}</span>
          </div>
          <ProgressBar value={done ? 1 : total ? issues / total : 0} />
          {!failed && <span className="text-sm text-mute">{done ? t('importRun.railNote') : t('importRun.lede')}</span>}
          {run?.counts && (
            <dl className="grid grid-cols-[1fr_auto] gap-x-2.5 gap-y-1 text-sm">
              {(['comments', 'attachments', 'timeEntries', 'changes', 'updated', 'renumbered'] as const)
                .filter((k) => run.counts?.[k])
                .map((k) => (
                  <span key={k} className="contents">
                    <dt>{t(`importRun.counts.${k}`)}</dt>
                    <dd className="text-right font-mono tabular-nums">{number.format(run.counts![k] ?? 0)}</dd>
                  </span>
                ))}
            </dl>
          )}
        </aside>
      </SplitPane>
    </>
  );
}
