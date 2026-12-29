import { Fragment, useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import type {
  CsvColumns,
  CsvPreview,
  FoldEnd,
  HierarchySample,
  ImportMapping,
  ImportPlan,
  IssueState,
  IssueType,
  MemberResponse,
  PersonTarget,
  PlanEpic,
  ProjectResponse,
  ProjectTarget,
  SampleKuproNode,
  SourceDescription,
} from '../../api/gen/types.gen';
import { ChevronDown, ChevronRight } from 'lucide-react';
import { Button, StatusRing, TypeTag } from '../../components/ui';
import { Wordmark } from '../../components/Wordmark';
import { useHours } from '../../lib/format';
import { states } from '../../lib/issues';
import { Chip, OkLine, SourceMark, TableCard, WarnLine } from './parts';
import { control, useSourceName } from './sources';
import {
  columnFilter,
  columnRoles,
  decideEpic,
  epicChoice,
  epicsByProject,
  formatBytes,
  groupTypesByName,
  matchOf,
  openEpicsToProjects,
  openQuestions,
  peopleCounts,
  pickedColumns,
  proposeEpicProject,
  type ColumnRole,
  type Decisions,
  type StepId,
} from './wizard';

export interface StepProps {
  mapping: ImportMapping;
  /** `decisions` says which question without a default this edit answers. */
  update(fn: (m: ImportMapping) => ImportMapping, decisions?: Partial<Decisions>): void;
  description: SourceDescription;
  plan?: ImportPlan;
  members: MemberResponse[];
  projects: ProjectResponse[];
  decided: Decisions;
  go(step: StepId): void;
  steps: StepId[];
  open: StepId[];
}

export function StepHead({ title, lede }: { title: string; lede?: ReactNode }) {
  return (
    <div className="flex flex-col gap-1">
      <h1 id="step-heading" tabIndex={-1} className="font-display text-xl font-bold outline-none">
        {title}
      </h1>
      {lede && <p className="text-mute">{lede}</p>}
    </div>
  );
}

function useNumber() {
  const { i18n } = useTranslation();
  const format = new Intl.NumberFormat(i18n.language);
  return (n: number) => format.format(n);
}

/** Samples a plan count carries, as "e.g. WEB-12, WEB-40". */
function Examples({ samples }: { samples?: { key: string | null; title: string; sourceId: string }[] }) {
  const { t } = useTranslation();
  if (!samples?.length) return null;
  return <span className="text-sm text-mute"> {t('importWizard.examples', { list: samples.map((s) => s.key ?? s.title).join(', ') })}</span>;
}

export function ProjectsStep({ mapping, update, description, projects, plan }: StepProps) {
  const { t } = useTranslation();
  const scope = mapping.scope?.projects ?? [];
  const all = description.projects ?? [];
  // An empty scope means every board that isn't archived, as boardsInScope reads it.
  const defaultIds = all.filter((p) => !p.archived).map((p) => p.id);
  const inScope = (id: string) => (scope.length === 0 ? defaultIds.includes(id) : scope.includes(id));
  const toggle = (id: string, on: boolean) =>
    update((m) => {
      const current = all.map((p) => p.id).filter(inScope);
      const next = on ? [...current, id] : current.filter((x) => x !== id);
      const isDefault = next.length === defaultIds.length && defaultIds.every((x) => next.includes(x));
      return { ...m, scope: { ...m.scope, projects: isDefault ? [] : next } };
    });
  const target = (id: string) => {
    const p = all.find((x) => x.id === id)!;
    return mapping.projects?.[id] ?? { key: p.key ?? '', name: p.name };
  };
  const setTarget = (id: string, value: { key: string; name: string; existing?: boolean }) =>
    update((m) => ({ ...m, projects: { ...m.projects, [id]: value } }));
  const boards = description.boards ?? [];
  const taken = plan?.projectKeysTaken ?? [];
  const missing = plan?.projectsMissing ?? [];
  // The footer says it too, but a conflict belongs next to the row that has it.
  const conflictOf = (key: string, existing?: boolean) => (existing ? missing.includes(key) : taken.includes(key));

  // Epics that can be projects of their own (task 055, prototype import-epics/03). Once folded by hand, a project stays so.
  const epics = epicsByProject(plan, all.map((p) => p.id).filter(inScope));
  const [folded, setFolded] = useState<Record<string, boolean>>({});
  const used = projects.map((p) => p.key);
  const anyDecided = Object.keys(mapping.epicProjects ?? {}).length > 0 || (mapping.scope?.skipEpics?.length ?? 0) > 0;

  return (
    <>
      <StepHead title={t('importWizard.projectsTitle')} lede={t('importWizard.projectsLede')} />
      {epics.size > 0 && (
        <div className="flex flex-wrap items-center gap-2 rounded-r2 border border-line bg-sunk px-3 py-2.5">
          <p className="min-w-60 flex-1">{t('importWizard.epicsLede', { type: levels(description)[0] ?? t('type.epic') })}</p>
          <Button onClick={() => update((m) => openEpicsToProjects(m, plan?.epics ?? [], used))}>{t('importWizard.epicsAllOpen')}</Button>
          <Button variant="ghost" disabled={!anyDecided} onClick={() => update((m) => ({ ...m, epicProjects: {}, scope: { ...m.scope, skipEpics: [] } }))}>
            {t('importWizard.epicsClear')}
          </Button>
        </div>
      )}
      {(taken.length > 0 || missing.length > 0) && (
        <div className="flex flex-col gap-1 rounded-r2 border border-warn bg-warn/14 px-3 py-2.5" role="alert">
          {taken.length > 0 && <WarnLine>{t('importWizard.blocked.projectKeys', { keys: taken.join(', ') })}</WarnLine>}
          {missing.length > 0 && <WarnLine>{t('importWizard.blocked.projectsMissing', { keys: missing.join(', ') })}</WarnLine>}
        </div>
      )}
      <TableCard stack>
        <thead>
          <tr>
            <th>
              <span className="sr-only">{t('importWizard.col.include')}</span>
            </th>
            <th>{t('importWizard.col.project')}</th>
            <th className="@max-[960px]:hidden">{t('importWizard.col.process')}</th>
            <th>{t('importWizard.col.into')}</th>
            <th>{t('importWizard.col.key')}</th>
          </tr>
        </thead>
        <tbody>
          {all.map((p) => {
            const tgt = target(p.id);
            const on = inScope(p.id);
            const onlyOne = on && all.filter((x) => inScope(x.id)).length === 1;
            const conflict = on && conflictOf(tgt.key, tgt.existing);
            const under = epics.get(p.id) ?? [];
            const open = under.length > 0 && !folded[p.id];
            return (
              <Fragment key={p.id}>
                <tr className={conflict ? 'bg-warn/14' : undefined}>
                  <td className="w-8 @max-[620px]:w-auto">
                    <input
                      type="checkbox"
                      checked={on}
                      disabled={onlyOne}
                      onChange={(e) => toggle(p.id, e.target.checked)}
                      aria-label={t('importWizard.importProject', { name: p.name })}
                    />
                  </td>
                  <td className="@max-[620px]:basis-[calc(100%-2rem)]">
                    {under.length > 0 ? (
                      <button
                        type="button"
                        className="-ml-1 inline-flex items-center gap-1 rounded-r1 px-1 text-left hover:bg-sel"
                        aria-expanded={open}
                        onClick={() => setFolded((f) => ({ ...f, [p.id]: open }))}
                      >
                        {open ? <ChevronDown size={14} className="shrink-0" aria-hidden="true" /> : <ChevronRight size={14} className="shrink-0" aria-hidden="true" />}
                        <span>
                          {p.name} <span className="text-sm text-mute">{t('importWizard.epicsCount', { count: under.length })}</span>
                        </span>
                      </button>
                    ) : (
                      p.name
                    )}
                  </td>
                  <td className="text-mute @max-[960px]:hidden">{p.process ?? ''}</td>
                  <td className="@max-[620px]:flex-1">
                    <select
                      className={`${control} w-44 @max-[620px]:w-full ${conflict && tgt.existing ? 'border-warn!' : ''}`}
                      value={tgt.existing ? tgt.key : ''}
                      disabled={!on}
                      aria-invalid={conflict && tgt.existing ? true : undefined}
                      aria-label={t('importWizard.intoFor', { name: p.name })}
                      onChange={(e) => {
                        const existing = projects.find((x) => x.key === e.target.value);
                        setTarget(p.id, existing ? { key: existing.key, name: existing.name, existing: true } : { key: p.key ?? '', name: p.name });
                      }}
                    >
                      <option value="">{t('importWizard.newProject')}</option>
                      {projects.map((x) => (
                        <option key={x.id} value={x.key}>
                          {x.name} ({x.key})
                        </option>
                      ))}
                    </select>
                  </td>
                  <td data-label={t('importWizard.col.key')}>
                    <input
                      className={`${control} w-24 font-mono ${conflict && !tgt.existing ? 'border-warn!' : ''}`}
                      value={tgt.key}
                      aria-invalid={conflict && !tgt.existing ? true : undefined}
                      disabled={!on || !!tgt.existing}
                      maxLength={10}
                      aria-label={t('importWizard.keyFor', { name: p.name })}
                      onChange={(e) => setTarget(p.id, { ...tgt, key: e.target.value.toUpperCase().replace(/[^A-Z0-9]/g, '') })}
                    />
                  </td>
                </tr>
                {open &&
                  under.map((epic) => {
                    const target = mapping.epicProjects?.[epic.sourceId];
                    return (
                      <EpicRow
                        key={epic.sourceId}
                        epic={epic}
                        type={levels(description)[0]}
                        choice={epicChoice(mapping, epic.sourceId)}
                        target={target}
                        projects={projects}
                        conflict={!!target && conflictOf(target.key, target.existing)}
                        onPick={(choice, existing) =>
                          update((m) => decideEpic(m, epic.sourceId, choice, existing ?? (choice === 'project' ? proposeEpicProject(m, epic, used) : undefined)))
                        }
                        onTarget={(next) => update((m) => decideEpic(m, epic.sourceId, 'project', next))}
                      />
                    );
                  })}
              </Fragment>
            );
          })}
        </tbody>
      </TableCard>
      {anyDecided && <p className="text-sm text-mute">{t('importWizard.epicsRest')}</p>}
      {boards.length > 0 && (
        <label className="mt-4 flex flex-col gap-1">
          <span className="text-sm font-semibold">{t('importWizard.boardLabel')}</span>
          <select
            className={`${control} max-w-md`}
            value={mapping.scope?.board ?? ''}
            onChange={(e) => update((m) => ({ ...m, scope: { ...m.scope, board: e.target.value || null } }))}
          >
            <option value="">{t('importWizard.boardNone')}</option>
            {boards.map((b) => (
              <option key={b.id} value={b.id}>
                {b.owner ? `${b.owner}: ${b.name}` : b.name}
              </option>
            ))}
          </select>
          <small className="text-sm text-mute">{t('importWizard.boardHint')}</small>
        </label>
      )}
    </>
  );
}

/** An Epic under its source project: it stays an Epic there, becomes a project, joins one, or is left out with what is under it. */
function EpicRow({
  epic,
  type,
  choice,
  target,
  projects,
  conflict,
  onPick,
  onTarget,
}: {
  epic: PlanEpic;
  type?: string;
  choice: ReturnType<typeof epicChoice>;
  target?: ProjectTarget;
  projects: ProjectResponse[];
  conflict: boolean;
  onPick(choice: ReturnType<typeof epicChoice>, existing?: ProjectTarget): void;
  onTarget(target: ProjectTarget): void;
}) {
  const { t } = useTranslation();
  const n = useNumber();
  const out = choice === 'out';
  const facts = [epic.status, t('importWizard.epicItems', { count: epic.items, n: n(epic.items) }), epic.imported ? t('importWizard.epicImported') : null]
    .filter(Boolean)
    .join(' · ');
  return (
    <tr className={conflict ? 'bg-warn/14' : choice === 'project' ? 'bg-acc/6' : undefined}>
      <td />
      <td className="@max-[620px]:basis-full">
        <span className="flex items-center gap-1.5 pl-5 @max-[960px]:items-start @max-[960px]:py-1 @max-[620px]:py-0">
          <span className="inline-flex h-4 shrink-0 items-center rounded-r1 border border-line px-1 text-sm font-semibold text-mute @max-[960px]:mt-0.5">{type ?? t('type.epic')}</span>
          <span className="flex min-w-0 flex-col">
            <span className={out ? 'text-mute line-through' : undefined}>{epic.title}</span>
            <span className="text-sm text-mute @min-[960px]:hidden">{facts}</span>
          </span>
        </span>
      </td>
      <td className="text-sm whitespace-nowrap text-mute @max-[960px]:hidden">{facts}</td>
      <td className="@max-[620px]:flex-1 @max-[620px]:pl-5!">
        <span className="flex flex-wrap items-center gap-1.5 py-1 @max-[620px]:py-0">
          <select
            className={`${control} w-44 @max-[620px]:w-full ${conflict && target?.existing ? 'border-warn!' : ''}`}
            value={target?.existing ? `key:${target.key}` : choice}
            aria-label={t('importWizard.intoFor', { name: epic.title })}
            aria-invalid={conflict && target?.existing ? true : undefined}
            onChange={(e) => {
              const existing = projects.find((p) => `key:${p.key}` === e.target.value);
              if (existing) onPick('project', { key: existing.key, name: existing.name, existing: true });
              else onPick(e.target.value as ReturnType<typeof epicChoice>);
            }}
          >
            <option value="epic">{t('importWizard.epicStays')}</option>
            <option value="project">{t('importWizard.newProject')}</option>
            <option value="out">{t('importWizard.epicOut')}</option>
            {projects.map((p) => (
              <option key={p.id} value={`key:${p.key}`}>
                {p.name} ({p.key})
              </option>
            ))}
          </select>
          {target && !target.existing && (
            <input
              className={`${control} w-44 @max-[620px]:w-full`}
              value={target.name}
              maxLength={100}
              aria-label={t('importWizard.nameFor', { name: epic.title })}
              onChange={(e) => onTarget({ ...target, name: e.target.value })}
            />
          )}
        </span>
      </td>
      <td data-label={target && t('importWizard.col.key')}>
        {target && (
          <input
            className={`${control} w-24 font-mono ${conflict && !target.existing ? 'border-warn!' : ''}`}
            value={target.key}
            disabled={target.existing}
            maxLength={10}
            aria-label={t('importWizard.keyFor', { name: epic.title })}
            aria-invalid={conflict && !target.existing ? true : undefined}
            onChange={(e) => onTarget({ ...target, key: e.target.value.toUpperCase().replace(/[^A-Z0-9]/g, '') })}
          />
        )}
      </td>
    </tr>
  );
}

/** Source levels, highest first, each with the type names the source ranks there. */
/**
 * Which board column is each item's state, assignee, dates and effort (Monday; prototype monday-columns/03): one
 * sentence per board, a plain question where Kupro can't tell, and the full choice behind Change.
 */
export function ColumnsStep({ mapping, update, description }: StepProps) {
  const { t } = useTranslation();
  const [open, setOpen] = useState<Record<string, boolean>>({});
  const scope = mapping.scope?.projects ?? [];
  const all = description.columns ?? [];
  const boards = (description.projects ?? []).filter((p) => (scope.length === 0 ? !p.archived : scope.includes(p.id)) && all.some((c) => c.project === p.id && c.roles?.length));
  const questions = openQuestions(description, mapping);
  const pick = (project: string, role: ColumnRole, column: string) =>
    update((m) => ({ ...m, scope: { ...m.scope, columns: { ...m.scope?.columns, [project]: { ...m.scope?.columns?.[project], [role]: column } } } }));

  return (
    <>
      <StepHead title={t('importWizard.columnsTitle')} lede={questions.length ? t('importWizard.columnsLedeAsk') : t('importWizard.columnsLedeClear')} />
      {boards.map((b) => {
        const columns = all.filter((c) => c.project === b.id);
        const picked = pickedColumns(description, mapping, b.id);
        const asks = questions.filter((q) => q.project === b.id);
        const name = (id?: string) => columns.find((c) => c.id === id)?.name;
        const fits = (role: ColumnRole) => columns.filter((c) => c.roles?.includes(role));
        const roleName = (role: ColumnRole) => t(`importWizard.role.${role === 'date' && picked.timeline ? 'dateFallback' : role}`);
        const said = columnRoles.filter((r) => picked[r] && !asks.some((q) => q.role === r));
        const rest = columns.filter((c) => c.field && !Object.values(picked).includes(c.id));
        return (
          <section key={b.id} aria-labelledby={`board-${b.id}`} className="flex flex-col gap-2.5 rounded-r2 border border-line bg-panel px-3.5 py-3">
            <div className="flex flex-wrap items-center gap-2">
              <h2 id={`board-${b.id}`} className="font-semibold">
                {b.name}
              </h2>
              {asks.length ? <Chip tone="warn">{t('importWizard.columnsQuestions', { count: asks.length })}</Chip> : <Chip tone="ok">{t('importWizard.columnsClear')}</Chip>}
              <button type="button" className="ml-auto text-sm text-acc-ink underline underline-offset-3" aria-expanded={!!open[b.id]} onClick={() => setOpen((o) => ({ ...o, [b.id]: !o[b.id] }))}>
                {open[b.id] ? t('importWizard.columnsDone') : t('importWizard.columnsChange')}
              </button>
            </div>
            {asks.map((q) => {
              const role = q.role as ColumnRole;
              const choices = fits(role);
              return (
                <fieldset key={role} className="flex flex-col gap-2 rounded-r2 border border-warn px-3 py-2.5">
                  <legend className="px-1 font-semibold">{t(`importWizard.ask.${role as 'status' | 'people' | 'timeline' | 'date'}`, { board: b.name, count: choices.length })}</legend>
                  {[...choices.map((c) => ({ id: c.id, name: c.name, labels: c.labels ?? [] })), { id: '', name: t('importWizard.columnNone'), labels: [] }].map((c) => (
                    <label key={c.id} className="flex cursor-pointer items-start gap-2 rounded-r1 border border-line px-2 py-1.5">
                      <input type="radio" className="mt-0.5" name={`${b.id}-${role}`} onChange={() => pick(b.id, role, c.id)} />
                      <span className="flex flex-col">
                        <span className="font-semibold">{c.name}</span>
                        {c.labels.length > 0 && <span className="text-sm text-mute">{c.labels.join(', ')}</span>}
                      </span>
                    </label>
                  ))}
                  <span className="text-sm text-mute">{t('importWizard.askRest')}</span>
                </fieldset>
              );
            })}
            {said.length > 0 ? (
              <p className="flex flex-wrap gap-x-3.5 gap-y-1 text-sm">
                {said.map((r) => (
                  <span key={r}>
                    <span className="font-semibold">{name(picked[r])}</span> → {roleName(r)}
                  </span>
                ))}
              </p>
            ) : (
              asks.length === 0 && <p className="text-sm text-mute">{t('importWizard.columnsNothing')}</p>
            )}
            {open[b.id] && (
              <dl className="grid grid-cols-[max-content_1fr] items-center gap-x-3 gap-y-1.5 text-sm">
                {columnRoles
                  .filter((r) => fits(r).length > 0)
                  .map((r) => (
                    <Fragment key={r}>
                      <dt className="text-mute">{roleName(r)}</dt>
                      <dd>
                        <select className={`${control} max-w-72`} value={picked[r] ?? ''} aria-label={t('importWizard.columnOn', { role: roleName(r), board: b.name })} onChange={(e) => pick(b.id, r, e.target.value)}>
                          <option value="">{t('importWizard.columnNoneOption')}</option>
                          {fits(r).map((c) => (
                            <option key={c.id} value={c.id}>
                              {c.labels?.length ? `${c.name} (${c.labels.slice(0, 3).join(', ')})` : c.name}
                            </option>
                          ))}
                        </select>
                      </dd>
                    </Fragment>
                  ))}
              </dl>
            )}
            {rest.length > 0 && <span className="text-sm text-mute">{t('importWizard.columnsRest', { list: rest.map((c) => c.name).join(', ') })}</span>}
          </section>
        );
      })}
    </>
  );
}

function levels(description: SourceDescription) {
  const byLevel = new Map<number, string[]>();
  for (const type of description.itemTypes ?? []) {
    if (type.level == null) continue;
    const names = byLevel.get(type.level) ?? [];
    if (!names.includes(type.name)) names.push(type.name);
    byLevel.set(type.level, names);
  }
  return [...byLevel.entries()].sort((a, b) => b[0] - a[0]).slice(0, 4).map(([, names]) => names.join(', '));
}

export function HierarchyStep({ mapping, update, description, plan, decided }: StepProps) {
  const { t } = useTranslation();
  const n = useNumber();
  const chosen = decided.fold ? mapping.fold : undefined;
  const names = levels(description);
  const targets: Record<FoldEnd, string[]> = {
    bottom: [t('type.epic'), t('type.feature'), t('type.task'), t('importWizard.foldTaskUnder')],
    top: [t('importWizard.foldEpicLabel'), t('type.epic'), t('type.feature'), t('type.task')],
  };
  const pick = (fold: FoldEnd) => update((m) => ({ ...m, fold }), { fold: true });

  return (
    <>
      <StepHead title={t('importWizard.hierarchyTitle')} lede={t('importWizard.hierarchyLede')} />
      <fieldset className="grid min-w-0 grid-cols-2 gap-2 max-[720px]:grid-cols-1">
        <legend className="pb-2 text-md font-semibold">{t('importWizard.foldLegend')}</legend>
        {(['bottom', 'top'] as const).map((fold) => {
          const counts = fold === 'bottom' ? plan?.foldBottom : plan?.foldTop;
          return (
            <label
              key={fold}
              className="flex min-w-0 cursor-pointer flex-col gap-2 rounded-r2 border border-line bg-panel p-3 hover:border-acc-ink has-checked:border-acc-ink has-checked:shadow-[inset_0_0_0_1px_var(--acc-ink)] has-focus-visible:outline-2 has-focus-visible:outline-offset-1 has-focus-visible:outline-acc-ink"
            >
              <span className="flex items-center gap-2">
                <input type="radio" name="fold" value={fold} checked={chosen === fold} onChange={() => pick(fold)} className="focus-visible:outline-none" />
                <b>{t(`importWizard.${fold === 'bottom' ? 'foldBottom' : 'foldTop'}`)}</b>
              </span>
              <span className="grid grid-cols-[auto_14px_1fr] gap-x-1.5 gap-y-0.5 text-sm">
                {targets[fold].map((to, i) => (
                  <span key={i} className="contents">
                    <span>{names[i] ?? t('importWizard.level', { n: i + 1 })}</span>
                    <span className="text-mute">→</span>
                    <span className={(fold === 'bottom' && i === 3) || (fold === 'top' && i === 0) ? 'font-semibold text-rev' : ''}>{to}</span>
                  </span>
                ))}
              </span>
              {counts && (
                <span className="font-mono text-sm">
                  {t('importWizard.foldCounts', { reparented: n(counts.reparented), promoted: n(counts.promoted), folded: n(counts.foldedTops) })}
                </span>
              )}
              <span className="text-sm text-mute">{t(`importWizard.${fold === 'bottom' ? 'foldBottomTrade' : 'foldTopTrade'}`)}</span>
            </label>
          );
        })}
      </fieldset>
      {plan?.sample && plan.sample.source.length > 0 && <HierarchyTrees sample={plan.sample} fold={chosen} kind={description.source.kind} />}
    </>
  );
}

/** Indent guides, one per level (prototype 07). */
function Guides({ depth }: { depth: number }) {
  return Array.from({ length: depth }, (_, i) => <span key={i} aria-hidden="true" className="ml-2.5 w-3.5 shrink-0 self-stretch border-l border-line" />);
}

const nodeRow =
  'flex h-[var(--row)] min-w-0 items-center gap-1.5 border-b border-line/55 pr-2 pl-1.5 last:border-b-0 outline-none focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-acc-ink';
const twin = 'bg-sel shadow-[inset_2px_0_0_var(--acc-ink)]';

/** Real branches in the source and where they land under the chosen fold. Hover or focus an item to find its twin. */
function HierarchyTrees({ sample, fold, kind }: { sample: HierarchySample; fold?: FoldEnd; kind: string }) {
  const { t } = useTranslation();
  const sourceName = useSourceName();
  const [hover, setHover] = useState<string | null>(null);
  const landed = fold === 'bottom' ? sample.bottom : fold === 'top' ? sample.top : undefined;
  const byId = new Map(landed?.map((n) => [n.sourceId, n]));
  const sourceKey = (id: string) => sample.source.find((x) => x.sourceId === id)?.key ?? `#${id}`;
  const tops = new Set(landed?.flatMap((n) => (n.labelOf ? [n.labelOf] : [])));
  const note = (n: SampleKuproNode) =>
    n.labelOf
      ? t('importWizard.treeLabel', { name: byId.get(n.labelOf)?.title ?? sourceKey(n.labelOf) })
      : tops.has(n.sourceId)
        ? t('importWizard.treeTop')
        : n.oldParent
          ? t('importWizard.treeMoved', { key: byId.get(n.oldParent)?.key ?? sourceKey(n.oldParent) })
          : n.promoted
            ? t('importWizard.treePromoted')
            : null;
  const twinProps = (id: string) => ({
    tabIndex: 0,
    onMouseEnter: () => setHover(id),
    onMouseLeave: () => setHover(null),
    onFocus: () => setHover(id),
    onBlur: () => setHover(null),
  });
  const pane = 'flex min-w-0 flex-col overflow-hidden rounded-r2 border border-line bg-panel';
  const head = 'flex h-[46px] items-center gap-2 border-b border-line bg-sunk px-2.5';
  const inSource = t('importWizard.treeIn', { name: sourceName(kind) });

  return (
    <div className="@container flex flex-col gap-2">
      <div className="grid grid-cols-[minmax(0,1fr)_minmax(0,1fr)] gap-2 @max-[920px]:grid-cols-1">
        <section className={pane} aria-label={inSource}>
          <header className={head}>
            <SourceMark kind={kind} />
            <b className="truncate">{inSource}</b>
          </header>
          <ul>
            {sample.source.map((n) => {
              const landedAs = byId.get(n.sourceId);
              return (
                // biome-ignore lint/a11y/useAriaPropsSupportedByRole: ARIA 1.2 allows aria-level on listitem; it exposes the tree depth.
                <li key={n.sourceId} aria-level={n.depth + 1} className={`${nodeRow} ${hover === n.sourceId ? twin : ''}`} {...twinProps(n.sourceId)}>
                  <Guides depth={n.depth} />
                  {landedAs && <StatusRing state={landedAs.state} />}
                  <span className="min-w-[66px] shrink-0 font-mono text-sm whitespace-nowrap text-mute">{n.key ?? `#${n.sourceId}`}</span>
                  <span className="inline-flex h-4 shrink-0 items-center rounded-r1 border border-line px-1 text-sm font-semibold text-mute">{n.type}</span>
                  <span className="min-w-[30%] flex-1 truncate" title={n.title}>
                    {n.title}
                  </span>
                </li>
              );
            })}
          </ul>
        </section>
        <section className={pane} aria-label={t('importWizard.treeInKupro')}>
          <header className={head}>
            <Wordmark size="sm" />
          </header>
          {landed ? (
            <ul>
              {landed.map((n) => {
                const text = note(n);
                return (
                  // biome-ignore lint/a11y/useAriaPropsSupportedByRole: ARIA 1.2 allows aria-level on listitem; it exposes the tree depth.
                  <li key={n.sourceId} aria-level={n.depth + 1} className={`${nodeRow} ${hover === n.sourceId ? twin : ''}`} {...twinProps(n.sourceId)}>
                    <Guides depth={n.depth} />
                    <StatusRing state={n.state} />
                    <span className="min-w-[66px] shrink-0 font-mono text-sm whitespace-nowrap text-mute">{n.key ?? '—'}</span>
                    <TypeTag type={n.type} />
                    <span className="min-w-[30%] flex-1 truncate" title={n.title}>
                      {n.title}
                    </span>
                    {text && (
                      <span className="max-w-[45%] min-w-18 shrink truncate rounded-r1 bg-warn/14 px-1.5 text-sm text-ink" title={text}>
                        {text}
                      </span>
                    )}
                  </li>
                );
              })}
            </ul>
          ) : (
            <p className="my-auto px-4 py-6 text-center text-mute">{t('importWizard.treePick')}</p>
          )}
        </section>
      </div>
      <p className="text-sm text-mute">{t('importWizard.treeLegend')}</p>
    </div>
  );
}

const kuproTypes: IssueType[] = ['epic', 'feature', 'task'];

/** A type or status scoped to one project shows only while that project is imported; shared ones always show. */
const projectInScope = (mapping: ImportMapping, project?: string | null) => !project || !mapping.scope?.projects?.length || mapping.scope.projects.includes(project);
const projectName = (description: SourceDescription, project?: string | null) => (project && description.projects?.find((p) => p.id === project)?.name) ?? '';

export function TypesStep({ mapping, update, description }: StepProps) {
  const { t } = useTranslation();
  const skipped = mapping.scope?.skipTypes ?? [];
  const set = (ids: string[], value: IssueType | 'skip') =>
    update((m) => {
      const skip = (m.scope?.skipTypes ?? []).filter((x) => !ids.includes(x));
      if (value === 'skip') return { ...m, scope: { ...m.scope, skipTypes: [...skip, ...ids] } };
      const types = { ...m.types };
      for (const id of ids) types[id] = { ...types[id], type: value };
      return { ...m, scope: { ...m.scope, skipTypes: skip }, types };
    });
  const setLabel = (ids: string[], label: string) =>
    update((m) => {
      const types = { ...m.types };
      for (const id of ids) types[id] = { type: types[id]?.type ?? 'task', ...types[id], label: label.trim() || null };
      return { ...m, types };
    });
  const scoped = (description.itemTypes ?? []).filter((type) => projectInScope(mapping, type.project));
  // Task 061 B2: types with no items in the source fold away below; they are skipped by default.
  const unused = new Set(scoped.filter((type) => type.inUse === false).map((type) => type.id));
  // Grouped apart, so one row never stands for types whose skip defaults differ.
  const rows = groupTypesByName(scoped.filter((type) => !unused.has(type.id)));
  const quiet = groupTypesByName(scoped.filter((type) => unused.has(type.id)));
  const row = (type: (typeof rows)[number]) => {
    const [first] = type.ids as [string];
    const target = mapping.types?.[first];
    const value = skipped.includes(first) ? 'skip' : (target?.type ?? 'task');
    return (
      <tr key={first}>
        <td className="@max-[620px]:basis-full">{type.name}</td>
        <td className="text-mute">{type.projects.map((p) => projectName(description, p)).join(', ')}</td>
        <td>
          <span className="flex items-center gap-2">
            <select
              className={control}
              value={value}
              aria-label={t('importWizard.typeFor', { name: type.name })}
              onChange={(e) => set(type.ids, e.target.value as IssueType | 'skip')}
            >
              {kuproTypes.map((k) => (
                <option key={k} value={k}>
                  {t(`type.${k}`)}
                </option>
              ))}
              <option value="skip">{t('importWizard.skip')}</option>
            </select>
            {value !== 'skip' && (
              <span className="@max-[480px]:hidden">
                <TypeTag type={value} />
              </span>
            )}
          </span>
        </td>
        <td data-label={t('importWizard.col.label')} className="@max-[620px]:ml-auto">
          <input
            className={`${control} w-32`}
            defaultValue={target?.label ?? ''}
            disabled={value === 'skip'}
            aria-label={t('importWizard.labelFor', { name: type.name })}
            onBlur={(e) => e.target.value.trim() !== (target?.label ?? '') && setLabel(type.ids, e.target.value)}
          />
        </td>
      </tr>
    );
  };
  const head = (
    <thead>
      <tr>
        <th>{t('importWizard.col.type')}</th>
        <th>{t('importWizard.col.project')}</th>
        <th>{t('importWizard.col.kuproType')}</th>
        <th>{t('importWizard.col.label')}</th>
      </tr>
    </thead>
  );

  return (
    <>
      <StepHead title={t('importWizard.typesTitle')} lede={t('importWizard.typesLede')} />
      <TableCard stack>
        {head}
        <tbody>{rows.map(row)}</tbody>
      </TableCard>
      {quiet.length > 0 && (
        <details className="text-sm">
          <summary className="cursor-pointer text-mute">{t('importWizard.unusedTypes', { count: quiet.length })}</summary>
          <div className="mt-2">
            <TableCard stack>
              {head}
              <tbody>{quiet.map(row)}</tbody>
            </TableCard>
          </div>
        </details>
      )}
    </>
  );
}

export function StatesStep({ mapping, update, description }: StepProps) {
  const { t } = useTranslation();
  const toReview = mapping.statusesToReview ?? [];
  const set = (id: string, state: IssueState) =>
    update((m) => ({ ...m, states: { ...m.states, [id]: state }, statusesToReview: (m.statusesToReview ?? []).filter((x) => x !== id) }));
  const typeName = (id?: string | null) => (id ? (description.itemTypes?.find((x) => x.id === id)?.name ?? '') : '');
  // A board's statuses count only when it is picked; an uploaded snapshot lists no boards and kept only the picked one's.
  const onBoard = (board?: string | null) => !board || !description.boards?.length || board === mapping.scope?.board;
  const shown = columnFilter(description, mapping);

  return (
    <>
      <StepHead title={t('importWizard.statesTitle')} lede={t('importWizard.statesLede')} />
      <TableCard stack>
        <thead>
          <tr>
            <th>{t('importWizard.col.state')}</th>
            <th>{t('importWizard.col.project')}</th>
            <th>{t('importWizard.col.category')}</th>
            <th>{t('importWizard.col.kuproState')}</th>
          </tr>
        </thead>
        <tbody>
          {(description.statuses ?? []).filter((s) => onBoard(s.board) && shown.status(s.id) && projectInScope(mapping, s.project)).map((s) => {
            const value = mapping.states?.[s.id] ?? 'todo';
            return (
              <tr key={s.id}>
                <td className="@max-[620px]:min-w-0 @max-[620px]:flex-1">
                  {s.name}
                  {s.itemType && <span className="ml-2 text-sm text-mute">{typeName(s.itemType)}</span>}
                  {s.category && <span className="hidden text-sm text-mute @max-[620px]:block">{s.category}</span>}
                </td>
                <td className="text-mute @max-[620px]:order-last @max-[620px]:basis-full">{projectName(description, s.project)}</td>
                <td className="text-mute @max-[620px]:hidden">{s.category ?? ''}</td>
                <td>
                  <span className="flex items-center gap-2 @max-[480px]:flex-wrap">
                    <StatusRing state={value} />
                    <select className={control} value={value} aria-label={t('importWizard.stateFor', { name: s.name })} onChange={(e) => set(s.id, e.target.value as IssueState)}>
                      {states.map((k) => (
                        <option key={k} value={k}>
                          {t(`state.${k}`)}
                        </option>
                      ))}
                    </select>
                    {toReview.includes(s.id) && <Chip tone="warn">{t('importWizard.checkThis')}</Chip>}
                  </span>
                </td>
              </tr>
            );
          })}
        </tbody>
      </TableCard>
    </>
  );
}

export function PeopleStep({ mapping, update, description, members }: StepProps) {
  const { t } = useTranslation();
  const humans = members.filter((m) => m.kind === 'human' && m.status === 'active');
  const set = (id: string, value: string) => {
    const target: PersonTarget = value.startsWith('m:')
      ? { action: 'member', memberId: value.slice(2) }
      : { action: value as PersonTarget['action'], memberId: null };
    update((m) => ({ ...m, people: { ...m.people, [id]: target } }));
  };
  const matchTone = { email: 'ok', name: 'warn', none: 'neutral', bot: 'neutral' } as const;

  return (
    <>
      <StepHead title={t('importWizard.peopleTitle')} lede={t('importWizard.peopleLede')} />
      <TableCard stack>
        <thead>
          <tr>
            <th>{t('importWizard.col.person')}</th>
            <th>{t('importWizard.col.match')}</th>
            <th>{t('importWizard.col.inKupro')}</th>
          </tr>
        </thead>
        <tbody>
          {(description.people ?? []).map((p) => {
            const target = mapping.people?.[p.id];
            const match = matchOf(p, target, members);
            const value = target?.action === 'member' ? `m:${target.memberId}` : (target?.action ?? 'placeholder');
            return (
              <tr key={p.id}>
                <td className="@max-[620px]:min-w-0 @max-[620px]:flex-1">
                  <span className="flex flex-col py-1 @max-[620px]:py-0">
                    <span>{p.name}</span>
                    {p.email && <span className="text-sm wrap-anywhere text-mute">{p.email}</span>}
                  </span>
                </td>
                <td>
                  <Chip tone={matchTone[match]}>{t(`importWizard.match.${match}`)}</Chip>
                </td>
                <td className="@max-[620px]:basis-full">
                  <select className={`${control} w-full max-w-72 min-w-44 @max-[620px]:max-w-none`} value={value} aria-label={t('importWizard.personFor', { name: p.name })} onChange={(e) => set(p.id, e.target.value)}>
                    {humans.map((m) => (
                      <option key={m.id} value={`m:${m.id}`}>
                        {m.name}
                      </option>
                    ))}
                    <option value="placeholder">{t('importWizard.asPlaceholder', { name: p.name })}</option>
                    <option value="invite" disabled={!p.email}>
                      {p.email ? t('importWizard.invite', { email: p.email }) : t('importWizard.inviteNoEmail')}
                    </option>
                    <option value="skip">{t('importWizard.skipPerson')}</option>
                  </select>
                </td>
              </tr>
            );
          })}
        </tbody>
      </TableCard>
    </>
  );
}

export function FieldsStep({ mapping, update, description }: StepProps) {
  const { t } = useTranslation();
  const labelFields = mapping.labelFields ?? [];
  const shown = columnFilter(description, mapping);
  const all = (description.fields ?? []).filter((f) => shown.field(f.id));
  // Only a select field has a choice to make; the rest always go to the details block, so they are one line, not rows.
  const selectable = (f: (typeof all)[number]) => f.kind === 'select' || f.kind === 'multi-select';
  const fields = all.filter(selectable);
  const rest = all.filter((f) => !selectable(f));
  const toggle = (id: string, on: boolean) =>
    update((m) => ({ ...m, labelFields: on ? [...(m.labelFields ?? []), id] : (m.labelFields ?? []).filter((x) => x !== id) }));

  return (
    <>
      <StepHead title={t('importWizard.fieldsTitle')} lede={t('importWizard.fieldsLede')} />
      {all.length === 0 && <p className="text-mute">{t('importWizard.noFields')}</p>}
      {fields.length > 0 && (
        <TableCard>
          <thead>
            <tr>
              <th>
                <span className="sr-only">{t('importWizard.col.include')}</span>
              </th>
              <th>{t('importWizard.col.field')}</th>
              <th>{t('importWizard.col.becomes')}</th>
            </tr>
          </thead>
          <tbody>
            {fields.map((f) => {
              const on = labelFields.includes(f.id);
              return (
                <tr key={f.id}>
                  <td className="w-8">
                    <input type="checkbox" checked={on} onChange={(e) => toggle(f.id, e.target.checked)} aria-label={t('importWizard.useField', { name: f.name })} />
                  </td>
                  <td>
                    {f.name}
                    {f.options && f.options.length > 0 && (
                      <span className="ml-2 text-sm text-mute">{t('importWizard.fieldOptions', { list: f.options.slice(0, 3).join(', '), count: f.options.length })}</span>
                    )}
                  </td>
                  <td>{on ? t('importWizard.becomesLabels') : t('importWizard.becomesDetails')}</td>
                </tr>
              );
            })}
          </tbody>
        </TableCard>
      )}
      {rest.length > 0 && (
        <details className="text-sm text-mute">
          <summary className="cursor-pointer">{t('importWizard.detailsFields', { count: rest.length })}</summary>
          <p className="mt-1">{rest.map((f) => f.name).join(', ')}</p>
        </details>
      )}
    </>
  );
}

export function EffortStep({ mapping, update, plan, decided }: StepProps) {
  const { t } = useTranslation();
  const hours = useHours();
  const noEffort = decided.effort && mapping.hoursPerPoint == null;
  // Ticking "no effort" clears the factor; unticking puts back what was typed.
  const typed = useRef(mapping.hoursPerPoint ?? null);
  return (
    <>
      <StepHead title={t('importWizard.effortTitle')} lede={t('importWizard.effortLede')} />
      <label className="flex flex-col gap-1">
        <span className="text-sm font-semibold">{t('importWizard.hoursPerPoint')}</span>
        <input
          // Uncontrolled: remount when "no effort" toggles, so the box shows the saved value, not the last typed one.
          key={String(noEffort)}
          className={`${control} w-32 font-mono`}
          inputMode="decimal"
          placeholder="6"
          disabled={noEffort}
          defaultValue={mapping.hoursPerPoint ?? ''}
          onChange={(e) => {
            const value = Number(e.target.value.replace(',', '.'));
            const valid = e.target.value.trim() !== '' && Number.isFinite(value) && value > 0;
            typed.current = valid ? value : null;
            update((m) => ({ ...m, hoursPerPoint: typed.current }), { effort: valid });
          }}
        />
        <small className="text-sm text-mute">{t('importWizard.hoursHint')}</small>
      </label>
      <label className="flex items-center gap-2">
        <input
          type="checkbox"
          checked={noEffort}
          onChange={(e) => {
            update((m) => ({ ...m, hoursPerPoint: e.target.checked ? null : typed.current }), { effort: e.target.checked || typed.current != null });
          }}
        />
        {t('importWizard.noEffort')}
      </label>
      {plan && <p className="text-sm text-mute">{t('importWizard.effortPlanned', { hours: hours(plan.effortHours) })}</p>}
    </>
  );
}

export function ReviewStep({ mapping, plan, decided, go, steps, description }: StepProps) {
  const { t, i18n } = useTranslation();
  const n = useNumber();
  const hours = useHours();
  const people = peopleCounts(mapping);
  const scope = mapping.scope?.projects ?? [];
  const keys = (description.projects ?? [])
    .filter((p) => scope.length === 0 || scope.includes(p.id))
    .map((p) => mapping.projects?.[p.id]?.key ?? p.key ?? p.name)
    .concat(Object.values(mapping.epicProjects ?? {}).map((p) => p.key));
  const rows: { step: StepId; label: string; value: string; ok: boolean }[] = [
    ...(steps.includes('hierarchy')
      ? [{ step: 'hierarchy' as const, label: t('importWizard.steps.hierarchy'), value: decided.fold && mapping.fold ? t(`importWizard.${mapping.fold === 'bottom' ? 'foldBottom' : 'foldTop'}`) : t('importWizard.notChosen'), ok: decided.fold }]
      : []),
    {
      step: 'effort',
      label: t('importWizard.steps.effort'),
      value:
        mapping.hoursPerPoint != null
          ? t('importWizard.perPoint', { hours: hours(mapping.hoursPerPoint) })
          : mapping.csv && !mapping.csv.points
            ? t('importWizard.hoursAsIs')
            : decided.effort
              ? t('importWizard.withoutEffort')
              : t('importWizard.perPointNotSet'),
      ok: decided.effort || !!(mapping.csv && !mapping.csv.points),
    },
    { step: 'people', label: t('importWizard.steps.people'), value: t('importWizard.peopleSummary', people), ok: true },
    { step: 'projects', label: t('importWizard.steps.projects'), value: keys.join(', '), ok: !plan?.projectKeysTaken?.length && !plan?.projectsMissing?.length },
  ];
  const warnings = plan
    ? ([
        ['statusesToReview', plan.statusesToReview],
        ['keysTaken', plan.keysTaken],
        ['newEpics', plan.newEpics],
        ['movedProject', plan.movedProject],
        ['conflicts', plan.conflicts],
        ['deletedInSource', plan.deletedInSource],
        ['deletedInKupro', plan.deletedInKupro],
        ['underDeleted', plan.underDeleted],
        ['unread', plan.unread],
        ['parentLoops', plan.parentLoops],
        ['skippedByScope', plan.skippedByScope],
        ['longDays', plan.longDays],
      ] as const).filter(([, c]) => c && c.count > 0)
    : [];

  return (
    <>
      <StepHead title={t('importWizard.reviewTitle')} lede={t('importWizard.reviewLede')} />
      <div className="grid grid-cols-[110px_1fr_auto] @max-[480px]:grid-cols-[auto_1fr_auto] items-center gap-x-3 gap-y-1.5 rounded-r2 border border-line bg-panel p-4">
        {rows.map((r) => (
          <span key={r.step} className="contents">
            <span className="font-semibold">{r.label}</span>
            {r.ok ? <span className="min-w-0 wrap-break-word">{r.value}</span> : <WarnLine>{r.value}</WarnLine>}
            <Button variant="ghost" className="h-6 px-2 text-sm" onClick={() => go(r.step)}>
              {t('importWizard.change')}
            </Button>
          </span>
        ))}
      </div>
      {plan && (
        <>
          <div className="grid grid-cols-4 rounded-r2 border border-line bg-panel @max-[480px]:grid-cols-2">
            {[
              [n(plan.create.count), t('importWizard.count.issues')],
              [steps.includes('hierarchy') && !decided.fold ? '—' : n(plan.reparented.count), t('importWizard.count.reparented')],
              [n(people.placeholders), t('importWizard.count.placeholders')],
              [formatBytes(plan.attachmentBytes, i18n.language), t('importWizard.count.attachments')],
            ].map(([value, label]) => (
              <div key={label} className="flex flex-col gap-0.5 border-r border-line px-3 py-2 last:border-r-0">
                <b className="font-mono text-xl font-normal tabular-nums">{value}</b>
                <span className="text-sm text-mute">{label}</span>
              </div>
            ))}
          </div>
          {(plan.effortByProject?.length ?? 0) > 0 && (
            <TableCard>
              <thead>
                <tr>
                  <th>{t('importWizard.col.project')}</th>
                  <th className="text-right!">{t('importWizard.col.effort')}</th>
                </tr>
              </thead>
              <tbody>
                {plan.effortByProject!.map((p) => (
                  <tr key={p.project}>
                    <td className="font-mono">{p.project}</td>
                    <td className="text-right font-mono tabular-nums">{hours(p.hours)}</td>
                  </tr>
                ))}
              </tbody>
            </TableCard>
          )}
          <Milestones plan={plan} />
          {warnings.length > 0 && (
            <div className="flex flex-col gap-1">
              {warnings.map(([key, c]) => (
                <WarnLine key={key}>
                  {t(`importWizard.warn.${key}`, { count: c!.count })}
                  <Examples samples={c!.samples} />
                </WarnLine>
              ))}
            </div>
          )}
          {warnings.length === 0 && <OkLine>{t('importWizard.noWarnings')}</OkLine>}
          <p className="text-sm text-mute">
            {t('importWizard.alsoCopied', {
              comments: n(plan.comments),
              changes: n(plan.changes),
              sprints: n(plan.sprintsToCreate ?? 0),
              labels: n(plan.labelsToCreate ?? 0),
            })}
          </p>
          {(plan.worklogs ?? 0) + (plan.worklogsSummed ?? 0) > 0 && (
            <p className="text-sm text-mute">{t('importWizard.worklogs', { entries: n(plan.worklogs ?? 0), summed: n(plan.worklogsSummed ?? 0) })}</p>
          )}
        </>
      )}
    </>
  );
}

/** The dates the import puts on the delivery plan (task 084): the source's versions that have one. */
function Milestones({ plan }: { plan: ImportPlan }) {
  const { t, i18n } = useTranslation();
  const date = new Intl.DateTimeFormat(i18n.language, { day: 'numeric', month: 'short', year: 'numeric', timeZone: 'UTC' });
  const milestones = plan.milestones ?? [];
  if (!milestones.length) return null;
  const more = (plan.milestonesToCreate ?? 0) - milestones.length;
  return (
    <div className="flex flex-col gap-1">
      <TableCard>
        <thead>
          <tr>
            <th>{t('importWizard.col.milestone')}</th>
            <th>{t('importWizard.col.project')}</th>
            <th className="text-right!">{t('importWizard.col.date')}</th>
          </tr>
        </thead>
        <tbody>
          {milestones.map((m, i) => (
            <tr key={i}>
              <td>{m.name}</td>
              <td className="font-mono">{m.project}</td>
              <td className="text-right whitespace-nowrap tabular-nums">{date.format(new Date(m.date))}</td>
            </tr>
          ))}
        </tbody>
      </TableCard>
      {more > 0 && <span className="text-sm text-mute">{t('importWizard.moreMilestones', { count: more })}</span>}
    </div>
  );
}

const csvFields = [
  'title',
  'key',
  'description',
  'type',
  'status',
  'priority',
  'assignee',
  'parent',
  'labels',
  'estimateHours',
  'points',
  'start',
  'due',
  'created',
  'project',
] as const;

/** The column step of a CSV source: which column holds what. Known exports (Jira, Linear) come pre-mapped. */
export function CsvColumnsTable({
  columns,
  preview,
  onChange,
}: {
  columns: CsvColumns;
  preview?: CsvPreview;
  onChange(columns: CsvColumns): void;
}) {
  const { t } = useTranslation();
  const headers = preview?.headers ?? [...new Set(csvFields.map((f) => columns[f]).filter((h): h is string => typeof h === 'string' && !!h))];
  const sample = (header: string | null | undefined) => {
    const at = header && preview ? preview.headers.indexOf(header) : -1;
    return at >= 0 ? (preview!.samples[0]?.[at] ?? '') : '';
  };

  return (
    <div className="flex flex-col gap-2">
      <h2 className="text-lg font-semibold">{t('importWizard.csvColumns')}</h2>
      {preview && (
        <p className="text-sm text-mute">
          {t('importWizard.csvLede', { rows: preview.rows, encoding: preview.encoding, delimiter: preview.delimiter })}{' '}
          {preview.columns.preset ? t('importWizard.csvPreset', { preset: preview.columns.preset }) : t('importWizard.csvGuess')}
        </p>
      )}
      <TableCard stack>
        <thead>
          <tr>
            <th>{t('importWizard.col.kuproField')}</th>
            <th>{t('importWizard.col.column')}</th>
            <th>{t('importWizard.col.sample')}</th>
          </tr>
        </thead>
        <tbody>
          {csvFields.map((field) => {
            const value = (columns[field] as string | null | undefined) ?? '';
            return (
              <tr key={field}>
                <td className="@max-[620px]:w-28">{t(`importWizard.csvField.${field}`)}</td>
                <td className="@max-[620px]:min-w-0 @max-[620px]:flex-1">
                  <select
                    className={`${control} max-w-56 @max-[620px]:w-full`}
                    value={value}
                    aria-label={t('importWizard.columnFor', { name: t(`importWizard.csvField.${field}`) })}
                    onChange={(e) => onChange({ ...columns, [field]: e.target.value || null })}
                  >
                    <option value="">{t('importWizard.csvNone')}</option>
                    {headers.map((h) => (
                      <option key={h} value={h}>
                        {h}
                      </option>
                    ))}
                  </select>
                </td>
                <td className="max-w-48 truncate text-sm text-mute @max-[620px]:max-w-none @max-[620px]:basis-full">{sample(value)}</td>
              </tr>
            );
          })}
        </tbody>
      </TableCard>
    </div>
  );
}
