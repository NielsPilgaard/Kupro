import { keepPreviousData, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { Ban, CalendarDays, ChevronDown, Copy, Hourglass, IterationCw, Link2, Maximize2, Minimize2, OctagonAlert, Search, Tag, X } from 'lucide-react';
import { useEffect, useId, useRef, useState, useSyncExternalStore, type ReactNode, type RefObject } from 'react';
import { useTranslation } from 'react-i18next';
import { useQuery } from '@tanstack/react-query';
import {
  addIssueRelationMutation,
  getIssueQueryKey,
  listIssuesOptions,
  listLabelsOptions,
  listSprintsOptions,
  removeIssueRelationMutation,
} from '../../api/gen/@tanstack/react-query.gen';
import type { IssueDetail, IssueType, MemberRef, RelationKind, UpdateIssueRequest } from '../../api/gen/types.gen';
import { useMarkdownUpload } from '../../api/attachments';
import { useChange, type Change } from '../../api/changes';
import { isAssignable, useIssue, useMembers, useUpdateIssue } from '../../api/issues';
import { useUi, type PalettePage } from '../../app/UiContext';
import { Highlight, Picker, type PickerOption } from '../../components/Picker';
import { Avatar, Button, Kbd, LabelPill, PriorityIcon, StatusRing, TypeIcon, TypeTag } from '../../components/ui';
import { useDate, useHours } from '../../lib/format';
import { priorities, states, types } from '../../lib/issues';
import { useShortcuts } from '../../lib/shortcuts';
import { useCloseWithTime, useTimeRegistration } from '../../api/time';
import { IssueTimeBox } from '../time/IssueTimeBox';
import { ActivityFeed } from './ActivityFeed';
import { IssueMenu } from './DeleteIssue';
import { closesPanel } from './outsidePress';
import { splitImportBlock } from './importBlock';
import { ImportBlockView, RichMarkdown } from './RichMarkdown';
import { useDescriptionDraft } from './useDescriptionDraft';

/** Same as Tailwind's 3xl breakpoint: from here the panel has room for two columns. */
const largeScreen = '(min-width: 120rem)';

function useMediaQuery(query: string) {
  return useSyncExternalStore(
    (onChange) => {
      const list = window.matchMedia(query);
      list.addEventListener('change', onChange);
      return () => list.removeEventListener('change', onChange);
    },
    () => window.matchMedia(query).matches,
  );
}

/**
 * Right-hand panel over list/board, full width on narrow screens (design guide). 640 px: chips, a planning strip and
 * tabs. Wide (large screens, or widened by hand): content on the left, every property in a rail on the right.
 */
export function IssuePanel({ workspace, issueKey, meName }: { workspace: string; issueKey: string; meName?: string }) {
  const { t } = useTranslation();
  const ui = useUi();
  const navigate = useNavigate();
  const qc = useQueryClient();
  const { data, error, isError, isPlaceholderData } = useIssue(workspace, issueKey);
  // Someone deleted it: what is still cached must not look like an issue that can be edited.
  const missing = (error as { code?: string } | null)?.code === 'issue_not_found';
  const issue = missing ? undefined : data;
  const [editing, setEditing] = useState(false);
  const largeScreenMatch = useMediaQuery(largeScreen);
  // A manual choice wins over the breakpoint, so Narrow works on large screens too.
  const [override, setOverride] = useState<boolean | null>(null);
  const wide = override ?? largeScreenMatch;
  const { setActiveKey } = ui;

  const panel = useRef<HTMLElement>(null);

  useEffect(() => setActiveKey(issueKey), [issueKey, setActiveKey]);

  // Opened on an import's old key: changes are announced under the issue's own key, so show it under that.
  const loaded = issue && !isPlaceholderData ? issue : undefined;
  useEffect(() => {
    if (!loaded || loaded.key === issueKey) return;
    qc.setQueryData(getIssueQueryKey({ path: { workspace, key: loaded.key } }), loaded);
    void navigate({ to: '.', replace: true, search: (prev: Record<string, unknown>) => ({ ...prev, issue: loaded.key }) });
  }, [loaded, issueKey, workspace, qc, navigate]);
  useShortcuts({ e: () => setEditing(true) });

  const close = () =>
    void navigate({
      to: '.',
      search: (prev: Record<string, unknown>) => ({
        ...prev,
        issue: undefined,
      }),
    });

  // A press on the page outside the panel closes it, as Escape does (task 068).
  useEffect(() => {
    const onDown = (e: PointerEvent) => {
      if (e.button !== 0 || !closesPanel(e.target, panel.current)) return;
      // The blur commits a field being edited (effort, dates). A changed title or description is [data-unsaved]: it
      // keeps the panel until its save lands.
      const active = document.activeElement;
      if (active instanceof HTMLElement && panel.current?.contains(active)) active.blur();
      void navigate({ to: '.', search: (prev: Record<string, unknown>) => ({ ...prev, issue: undefined }) });
    };
    document.addEventListener('pointerdown', onDown);
    return () => document.removeEventListener('pointerdown', onDown);
  }, [navigate]);

  return (
    <aside
      ref={panel}
      aria-label={t('issue.detail', { key: issueKey })}
      className={`flex shrink-0 flex-col border-l border-line bg-panel max-md:fixed max-md:inset-0 max-md:bottom-[var(--tabbar)] max-md:z-30 max-md:w-full ${wide ? 'w-[min(1040px,66vw)]' : 'w-[min(640px,100%)]'}`}
    >
      <header className="flex h-[var(--topbar)] shrink-0 items-center gap-2 border-b border-line px-4">
        {issue && <StatusRing state={issue.state} />}
        <span className="font-mono text-sm text-mute">{issueKey}</span>
        {issue && <TypeTag type={issue.type} />}
        {issue?.parent && (
          <span className="flex min-w-0 items-center gap-1 text-sm text-mute">
            <span aria-hidden="true">·</span>
            <ParentLink issueRef={issue.parent} />
          </span>
        )}
        <button
          type="button"
          onClick={() => setOverride(!wide)}
          className="ml-auto rounded-r1 p-1 text-mute hover:bg-sel hover:text-ink max-md:hidden"
          aria-label={t(wide ? 'issue.narrow' : 'issue.widen')}
          aria-pressed={wide}
          title={t(wide ? 'issue.narrow' : 'issue.widen')}
        >
          {wide ? <Minimize2 size={16} strokeWidth={1.5} /> : <Maximize2 size={16} strokeWidth={1.5} />}
        </button>
        <span className="max-md:ml-auto">{!missing && <IssueMenu key={issueKey} workspace={workspace} issueKey={issueKey} />}</span>
        <button type="button" onClick={close} className="rounded-r1 p-1 text-mute hover:bg-sel hover:text-ink" aria-label={t('common.close')}>
          <X size={16} strokeWidth={1.5} />
        </button>
      </header>
      {isError && <LoadError issueKey={issueKey} error={error} />}
      {issue && (
        <IssueBody key={issue.key} workspace={workspace} issue={issue} loading={isPlaceholderData} wide={wide} editing={editing} setEditing={setEditing} meName={meName} />
      )}
    </aside>
  );
}

/** A deleted issue says who deleted it and when; its title is gone with it (task 060 D6). */
function LoadError({ issueKey, error }: { issueKey: string; error: unknown }) {
  const { t } = useTranslation();
  const date = useDate();
  // The API adds this to the 404 (IssueDeletionTrace); problem details have no generated type for it.
  const deletion = (error as { deletion?: { key: string; by: MemberRef; at: string } } | null)?.deletion;
  return deletion ? (
    <p data-sensitive className="p-4 text-mute">
      {t('errors.issueDeleted', { key: deletion.key, name: deletion.by.name, date: date(deletion.at) })}
    </p>
  ) : (
    <p className="p-4 text-bad">{t('errors.issueNotFound', { key: issueKey })}</p>
  );
}

type Tab = 'details' | 'children' | 'relations' | 'activity';

/**
 * Summary and tabs (task 046, prototype 04): four tiles answer where it is, who has it, how urgent and when; a
 * planning line follows; the rest sits in tabs that open on Details. Activity is the last tab, not the default.
 */
function IssueBody({
  workspace,
  issue,
  loading,
  wide,
  editing,
  setEditing,
}: {
  workspace: string;
  issue: IssueDetail;
  /** `issue` is the list row: everything is read-only, and what a row doesn't have shows as loading, never as empty. */
  loading: boolean;
  wide: boolean;
  editing: boolean;
  setEditing(v: boolean): void;
  meName?: string;
}) {
  const { t } = useTranslation();
  const ui = useUi();
  const hours = useHours();
  const update = useUpdateIssue(workspace);
  const save = (body: UpdateIssueRequest) => update.mutate({ path: { workspace, key: issue.key }, body });
  const time = useTimeRegistration(workspace);
  const closeWithTime = useCloseWithTime(workspace);
  const [title, setTitle] = useState(issue.title);
  // The row can be older than the detail, and a blur saves what an input holds: start over when the detail arrives.
  const [seededFromRow, setSeededFromRow] = useState(loading);
  if (seededFromRow !== loading) {
    setSeededFromRow(loading);
    setTitle(issue.title);
  }
  // Held here, not in Description: a tab switch unmounts Description, and a draft must survive that.
  const conflictSection = useRef<HTMLElement>(null);
  const description = useDescriptionDraft(workspace, issue, conflictSection);
  const [chosenTab, setTab] = useState<Tab>('details');
  // E edits the description, so it has to be the visible tab.
  const tab = editing ? 'details' : chosenTab;
  const { data: members } = useMembers(workspace);
  const [picker, setPicker] = useState<PalettePage | null>(null);
  const { data: labels } = useQuery({
    ...listLabelsOptions({ path: { workspace } }),
    enabled: picker === 'label',
  });

  // S/A/P/L open the pickers here instead of the palette while this issue is the active one.
  const { activeKey, setPickerOverride } = ui;
  useEffect(() => {
    setPickerOverride((page) => {
      if (loading || activeKey !== issue.key || page === 'root') return false;
      setPicker(page);
      return true;
    });
    return () => setPickerOverride(null);
  }, [activeKey, issue.key, loading, setPickerOverride]);
  const controlled = (page: PalettePage) => ({
    open: picker === page,
    onOpenChange: (o: boolean) => setPicker(o ? page : null),
  });

  // Assignees are people: they answer for the work (ADR-008).
  const assignees: PickerOption[] = [
    {
      value: NONE,
      label: t('issue.unassigned'),
      icon: <Avatar member={null} size={20} />,
    },
    ...(members ?? []).filter(isAssignable).map((m) => ({
      value: m.id,
      label: m.name,
      icon: <Avatar member={{ id: m.id, name: m.name, kind: m.kind }} size={20} />,
    })),
  ];
  const labelNames = [...new Set([...issue.labels, ...(labels ?? []).map((l) => l.name)])];
  const childrenDone = issue.children.filter((c) => c.state === 'done').length;
  const blocked = issue.relations.some((r) => r.type === 'blockedBy');

  const state = (
    <Picker
      {...controlled('state')}
      label={t('issue.state')}
      placeholder={t('palette.placeholder.state')}
      disabled={loading}
      options={states.map((x, i) => ({
        value: x,
        label: t(`state.${x}`),
        icon: <StatusRing state={x} />,
        key: String(i + 1),
      }))}
      selected={[issue.state]}
      onPick={(v) => void closeWithTime(issue.key, v as IssueDetail['state'], () => save({ state: v as IssueDetail['state'] }))}
      className={tileValue}
    >
      <StatusRing state={issue.state} />
      <span className="truncate">{t(`state.${issue.state}`)}</span>
    </Picker>
  );
  const assignee = (
    <Picker
      {...controlled('assign')}
      label={t('issue.assignee')}
      placeholder={t('palette.placeholder.assign')}
      disabled={loading}
      options={assignees}
      selected={[issue.assignee?.id ?? NONE]}
      onPick={(v) => save(v === NONE ? { clear: ['assignee'] } : { assignee: v })}
      className={`${tileValue} ${issue.assignee ? '' : 'font-normal text-mute'}`}
    >
      <Avatar member={issue.assignee} size={20} />
      <span data-sensitive className="truncate">{issue.assignee?.name ?? t('issue.unassigned')}</span>
    </Picker>
  );
  const priority = (
    <Picker
      {...controlled('priority')}
      label={t('issue.priority')}
      placeholder={t('palette.placeholder.priority')}
      disabled={loading}
      options={priorities.map((x, i) => ({
        value: x,
        label: t(`priority.${x}`),
        icon: <PriorityIcon priority={x} />,
        key: String((i + 1) % 5),
      }))}
      selected={[issue.priority]}
      onPick={(v) => save({ priority: v as IssueDetail['priority'] })}
      className={`${tileValue} ${issue.priority === 'none' ? 'font-normal text-mute' : ''}`}
    >
      <PriorityIcon priority={issue.priority} />
      <span className="truncate">{t(`priority.${issue.priority}`)}</span>
    </Picker>
  );
  const due = (
    <DateInput
      key={`due-${loading}`}
      value={issue.dueDate}
      readOnly={loading}
      label={t('issue.dueDate')}
      placeholder={t('issue.noDueDate')}
      onCommit={(v) => save(v ? { dueDate: v } : { clear: ['dueDate'] })}
      className="-mx-1 h-8 w-[calc(100%+0.5rem)] min-w-0 rounded-r1 bg-transparent px-1 font-semibold hover:bg-sel focus:bg-sel"
    />
  );
  const labelPicker = (
    <Picker
      {...controlled('label')}
      multi
      label={t('issue.labels')}
      placeholder={t('palette.placeholder.label')}
      shortcut="L"
      disabled={loading}
      options={labelNames.map((name) => ({
        value: name,
        label: name,
        icon: <LabelDot name={name} />,
      }))}
      selected={issue.labels}
      onPick={(v) => save(issue.labels.includes(v) ? { removeLabels: [v] } : { addLabels: [v] })}
      onCreate={(name) => save({ addLabels: [name] })}
      // There is room here: labels wrap instead of being cut off (task 068).
      className="min-h-7 flex-wrap bg-sunk px-2 py-1 hover:bg-sel aria-expanded:bg-sel"
    >
      {issue.labels.length === 0 ? (
        <>
          <Tag size={14} strokeWidth={1.5} aria-hidden="true" className="text-mute" />
          <span className="text-mute">{t('issue.noLabels')}</span>
        </>
      ) : (
        issue.labels.map((l) => <LabelPill key={l} name={l} wrap />)
      )}
    </Picker>
  );
  const type = (
    <Picker
      label={t('issue.type')}
      placeholder={t('picker.type')}
      disabled={loading}
      options={types.map((x) => ({
        value: x,
        label: t(`type.${x}`),
        icon: <TypeIcon type={x} />,
      }))}
      selected={[issue.type]}
      onPick={(v) => save({ type: v as IssueType })}
    >
      <TypeIcon type={issue.type} /> {t(`type.${issue.type}`)}
    </Picker>
  );
  const sprint = <SprintSelect workspace={workspace} issue={issue} disabled={loading} onChange={(id) => save(id ? { sprint: id } : { clear: ['sprint'] })} />;
  const start = (
    <label className="flex h-7 items-center gap-1.5 rounded-r1 bg-sunk pl-2 text-sm hover:bg-sel">
      <CalendarDays size={14} strokeWidth={1.5} aria-hidden="true" className="shrink-0 text-mute" />
      <span className="text-mute">{t('issue.start')}</span>
      <DateInput
        key={`start-${loading}`}
        value={issue.startDate}
        readOnly={loading}
        label={t('issue.startDate')}
        placeholder={t('issue.noStart')}
        onCommit={(v) => save(v ? { startDate: v } : { clear: ['startDate'] })}
        className="h-7 bg-transparent pr-2 pl-0.5 font-mono text-sm"
      />
    </label>
  );
  const effort = (
    <span className="flex items-center gap-2">
      <label className="flex h-7 items-center gap-1.5 rounded-r1 bg-sunk px-2 focus-within:outline-2 focus-within:outline-acc hover:bg-sel">
        <Hourglass size={14} strokeWidth={1.5} aria-hidden="true" className="shrink-0 text-mute" />
        <NumberInput
          key={String(loading)}
          value={issue.effort}
          readOnly={loading}
          label={t('issue.effort')}
          onCommit={(v) => save(v === null ? { clear: ['effort'] } : { effort: v })}
        />
        <span className="text-sm text-mute">{t('issue.hoursUnit')}</span>
      </label>
      {issue.childEffort != null && <span className="text-sm text-mute">{t('issue.childEffort', { hours: hours(issue.childEffort) })}</span>}
    </span>
  );

  const titleRow = (
    <textarea
      value={title}
      rows={1}
      readOnly={loading}
      aria-label={t('issue.title')}
      // Unsaved: an outside press blurs (saves) and keeps the panel, so a failed save leaves the text here (task 068).
      data-unsaved={title.trim() && title.trim() !== issue.title ? '' : undefined}
      onChange={(e) => setTitle(e.target.value)}
      onBlur={() => !loading && title.trim() && title !== issue.title && save({ title: title.trim() })}
      onKeyDown={(e) => {
        if (e.key === 'Enter') {
          e.preventDefault();
          e.currentTarget.blur();
        }
      }}
      className="field-sizing-content -mx-1 min-w-0 resize-none rounded-r1 bg-transparent px-1 font-display text-xl font-bold focus:bg-sunk"
    />
  );
  const descriptionSection = loading ? (
    <Loading />
  ) : (
    <Description
      workspace={workspace}
      issue={issue}
      section={conflictSection}
      text={description}
      editing={editing}
      setEditing={setEditing}
    />
  );
  const children = loading ? (
    <Loading />
  ) : issue.children.length > 0 ? (
    <section className="flex flex-col gap-1" aria-label={t('issue.subtasks')}>
      <ChildProgress done={childrenDone} total={issue.children.length} />
      {issue.children.map((child) => (
        <IssueLink key={child.key} issueRef={child} />
      ))}
    </section>
  ) : (
    <p className="text-mute">{t('issue.noSubtasks')}</p>
  );
  const activity = (
    <>
      <ActivityFeed workspace={workspace} issueKey={issue.key} />
      {!loading && <p data-sensitive className="text-sm text-mute">{t('issue.createdBy', { name: issue.createdBy.name })}</p>}
    </>
  );

  const tabs: { id: Tab; label: string; count?: ReactNode }[] = [
    { id: 'details', label: t('issue.details') },
    {
      id: 'children',
      label: t('issue.subtasks'),
      count: issue.children.length ? `${childrenDone}/${issue.children.length}` : undefined,
    },
    {
      id: 'relations',
      label: t('issue.relations'),
      count: issue.relations.length ? <span className={blocked ? 'font-semibold text-bad' : ''}>{issue.relations.length}</span> : undefined,
    },
    { id: 'activity', label: t('feed.title') },
  ];

  return (
    <div data-clear-corner="" className="@container flex min-h-0 flex-1 flex-col overflow-auto">
      <div className={`flex flex-col gap-3 px-4 pt-4 ${wide ? '@3xl:px-6' : ''}`}>
        {titleRow}
        <div className="grid grid-cols-2 gap-2 @lg:grid-cols-4">
          <Tile label={t('issue.state')} shortcut="S">
            {state}
          </Tile>
          <Tile label={t('issue.assignee')} shortcut="A">
            {assignee}
          </Tile>
          <Tile label={t('issue.priority')} shortcut="P">
            {priority}
          </Tile>
          <Tile label={t('issue.due')}>{due}</Tile>
        </div>
        <div role="group" aria-label={t('issue.planning')} className="flex flex-wrap items-center gap-2">
          {sprint}
          {effort}
          {start}
          {type}
          {labelPicker}
          {time.canLog && !loading && <IssueTimeBox workspace={workspace} issueKey={issue.key} owner={time.owner} compact />}
        </div>
      </div>
      {/* A direct child of the scroller, so it stays in view while the tab's content scrolls. */}
      <div
        role="tablist"
        aria-label={t('issue.sections')}
        className={`sticky top-0 z-10 mt-3 flex shrink-0 gap-4 border-b border-line bg-panel px-4 ${wide ? '@3xl:px-6' : ''}`}
      >
        {tabs.map((x) => (
          <button
            key={x.id}
            type="button"
            role="tab"
            id={`issue-tab-${x.id}`}
            aria-selected={tab === x.id}
            aria-controls="issue-tabpanel"
            onClick={() => setTab(x.id)}
            className={`-mb-px flex h-10 items-center gap-1.5 border-b-2 ${tab === x.id ? 'border-acc-ink font-semibold' : 'border-transparent text-mute hover:text-ink'}`}
          >
            {x.label}
            {x.count != null && <span className="text-xs font-normal text-mute">{x.count}</span>}
          </button>
        ))}
      </div>
      <div role="tabpanel" id="issue-tabpanel" aria-labelledby={`issue-tab-${tab}`} className={`flex flex-col gap-4 p-4 ${wide ? '@3xl:px-6' : ''}`}>
        {tab === 'details' && descriptionSection}
        {tab === 'children' && children}
        {tab === 'relations' && (loading ? <Loading /> : <Relations workspace={workspace} issue={issue} />)}
        {tab === 'activity' && activity}
      </div>
    </div>
  );
}

/** A tile's value: the trigger reads as text, not as a box (prototype 04). */
const tileValue = '-mx-1 h-8 px-1 font-semibold hover:bg-sel aria-expanded:bg-sel';

function Tile({ label, shortcut, children }: { label: string; shortcut?: string; children: ReactNode }) {
  return (
    <div className="group/tile flex min-w-0 flex-col gap-1 rounded-r2 border border-line bg-bg px-2.5 pt-2 pb-1.5">
      <span aria-hidden="true" className="flex items-center gap-2 text-xs font-semibold tracking-wide text-mute uppercase">
        <span className="truncate">{label}</span>
        {shortcut && (
          <span className="ml-auto opacity-0 group-hover/tile:opacity-100">
            <Kbd>{shortcut}</Kbd>
          </span>
        )}
      </span>
      {children}
    </div>
  );
}

function Loading() {
  const { t } = useTranslation();
  return <p className="text-mute">{t('common.loading')}</p>;
}

function Description({
  workspace,
  issue,
  section,
  text,
  editing,
  setEditing,
}: {
  workspace: string;
  issue: IssueDetail;
  section: RefObject<HTMLElement | null>;
  text: ReturnType<typeof useDescriptionDraft>;
  editing: boolean;
  setEditing(v: boolean): void;
}) {
  const { t } = useTranslation();
  const { draft, setDraft, conflict } = text;
  const upload = useMarkdownUpload(workspace, issue.key, setDraft);
  const { body, block } = splitImportBlock(issue.description ?? '');
  return (
    <section
      ref={section}
      className="flex flex-col gap-2"
      aria-label={t('issue.description')}
      data-unsaved={text.unsaved ? '' : undefined}
    >
      {conflict && (
        <div role="alert" className="flex flex-col gap-2 rounded-r2 border border-warn bg-warn/14 p-3 text-sm">
          <p>{t('issue.conflict.title')}</p>
          <p className="text-mute">{t(conflict.diff ? 'issue.conflict.diff' : 'issue.conflict.current')}</p>
          <pre className="max-h-60 overflow-auto rounded-r1 bg-panel px-2.5 py-2 font-mono text-xs whitespace-pre-wrap">{conflict.diff || conflict.description}</pre>
          <div className="flex flex-wrap gap-2">
            <Button variant="primary" onClick={text.keepMine}>
              {t('issue.conflict.keepMine')}
            </Button>
            <Button onClick={text.dropMine}>{t('issue.conflict.dropMine')}</Button>
          </div>
        </div>
      )}
      {editing || conflict ? (
        <textarea
          autoFocus={editing}
          value={draft}
          aria-label={t('issue.description')}
          onChange={(e) => setDraft(e.target.value)}
          onBlur={() => {
            setEditing(false);
            // With a conflict open, the person chooses with its buttons.
            if (text.unsaved && !conflict) text.save();
          }}
          onKeyDown={(e) => {
            if (e.key === 'Escape' || (e.key === 'Enter' && (e.ctrlKey || e.metaKey))) {
              e.preventDefault();
              e.stopPropagation();
              e.currentTarget.blur();
            }
          }}
          placeholder={t('issue.descriptionPlaceholder')}
          {...upload}
          className="min-h-60 rounded-r1 border border-line bg-panel p-2 font-mono text-md"
        />
      ) : body.trim() ? (
        <div className="group relative" onDoubleClick={() => setEditing(true)}>
          <Button
            variant="ghost"
            className="absolute top-0 right-0 h-6 px-2 text-sm opacity-0 group-hover:opacity-100 focus:opacity-100"
            onClick={() => setEditing(true)}
          >
            {t('common.edit')} <Kbd>E</Kbd>
          </Button>
          <RichMarkdown workspace={workspace}>{body}</RichMarkdown>
        </div>
      ) : (
        <button type="button" onClick={() => setEditing(true)} className="rounded-r1 border border-dashed border-line p-3 text-left text-mute">
          {t('issue.descriptionPlaceholder')}
        </button>
      )}
      {block && <ImportBlockView workspace={workspace} block={block} />}
    </section>
  );
}

function ChildProgress({ done, total }: { done: number; total: number }) {
  const { t } = useTranslation();
  return (
    <div className="mb-1 flex items-center gap-2 text-sm text-mute">
      {t('issue.childrenDone', { done, total })}
      <span className="h-1 w-24 overflow-hidden rounded-full bg-line" aria-hidden="true">
        <span className="block h-1 bg-ok" style={{ width: `${(done / total) * 100}%` }} />
      </span>
    </div>
  );
}

function ParentLink({ issueRef }: { issueRef: { key: string; title: string } }) {
  const navigate = useNavigate();
  return (
    <button
      type="button"
      onClick={() =>
        void navigate({
          to: '.',
          search: (prev: Record<string, unknown>) => ({
            ...prev,
            issue: issueRef.key,
          }),
        })
      }
      className="min-w-0 truncate rounded-r1 px-1 hover:bg-sel hover:text-ink"
    >
      <span className="font-mono">{issueRef.key}</span> <span data-sensitive>{issueRef.title}</span>
    </button>
  );
}

function SprintSelect({ workspace, issue, disabled, onChange }: { workspace: string; issue: IssueDetail; disabled: boolean; onChange(id: string | null): void }) {
  const { t } = useTranslation();
  const { data: sprints } = useQuery(
    listSprintsOptions({
      path: { workspace },
      query: { project: issue.projectKey, state: ['planned', 'active'] },
    }),
  );
  const open = sprints?.find((s) => s.id === issue.sprintId);
  // Done/canceled issues keep a closed sprint: look it up for the label only, it stays unassignable.
  const { data: closed } = useQuery({
    ...listSprintsOptions({
      path: { workspace },
      query: { project: issue.projectKey, state: ['closed'] },
    }),
    enabled: !!issue.sprintId && !!sprints && !open,
  });
  const current = open ?? closed?.find((s) => s.id === issue.sprintId);
  return (
    <Picker
      label={t('issue.sprint')}
      disabled={disabled}
      placeholder={t('picker.sprint')}
      options={[
        { value: NONE, label: t('issue.noSprint'), icon: <SprintIcon /> },
        ...(sprints ?? []).map((s) => ({
          value: s.id,
          label: s.name,
          icon: <SprintIcon active={s.state === 'active'} />,
          hint: s.state === 'active' ? t('sprint.active') : undefined,
        })),
      ]}
      selected={[issue.sprintId ?? NONE]}
      onPick={(v) => onChange(v === NONE ? null : v)}
    >
      <SprintIcon active={current?.state === 'active'} />
      {current ? <span data-sensitive>{current.name}</span> : <span className="text-mute">{t('issue.noSprint')}</span>}
    </Picker>
  );
}

/** Option value for "none" (unassigned, no sprint): cmdk needs a non-empty value. */
const NONE = 'none';

function LabelDot({ name }: { name: string }) {
  return <span className={`size-2 rounded-full ${name === 'bug' ? 'bg-bad' : 'bg-mute'}`} />;
}

function SprintIcon({ active = false }: { active?: boolean }) {
  return <IterationCw size={14} strokeWidth={1.5} aria-hidden="true" className={active ? 'text-acc-ink' : 'text-mute'} />;
}

const relationIcon: Record<RelationKind, ReactNode> = {
  blocks: <OctagonAlert size={14} strokeWidth={1.5} aria-hidden="true" className="text-bad" />,
  blockedBy: <Ban size={14} strokeWidth={1.5} aria-hidden="true" className="text-warn" />,
  relates: <Link2 size={14} strokeWidth={1.5} aria-hidden="true" className="text-mute" />,
  duplicates: <Copy size={14} strokeWidth={1.5} aria-hidden="true" className="text-mute" />,
  duplicatedBy: <Copy size={14} strokeWidth={1.5} aria-hidden="true" className="text-mute" />,
};

/** The same icons, all in text-mute: the add form shows no red until a relation exists (task 045). */
const relationFormIcon: Record<RelationKind, ReactNode> = {
  blocks: <OctagonAlert size={14} strokeWidth={1.5} aria-hidden="true" className="text-mute" />,
  blockedBy: <Ban size={14} strokeWidth={1.5} aria-hidden="true" className="text-mute" />,
  relates: relationIcon.relates,
  duplicates: relationIcon.duplicates,
  duplicatedBy: relationIcon.duplicatedBy,
};

function NumberInput({ value, label, readOnly, onCommit }: { value: number | null; label: string; readOnly: boolean; onCommit(v: number | null): void }) {
  const [text, setText] = useState(value?.toString() ?? '');
  return (
    <input
      inputMode="decimal"
      aria-label={label}
      value={text}
      readOnly={readOnly}
      onChange={(e) => setText(e.target.value)}
      onBlur={() => {
        if (readOnly) return;
        const parsed = text.trim() === '' ? null : Number(text.replace(',', '.'));
        if (parsed !== value && (parsed === null || !Number.isNaN(parsed))) onCommit(parsed);
      }}
      placeholder="–"
      className="field-sizing-content h-7 max-w-[7ch] min-w-[2ch] bg-transparent font-mono tabular-nums outline-none focus-visible:outline-none"
    />
  );
}

function DateInput({
  value,
  label,
  placeholder,
  readOnly,
  onCommit,
  className,
}: {
  value: string | null;
  label: string;
  /** Shown instead of the browser's empty mask (dd-mm-yyyy) until the field has a date or focus. */
  placeholder: string;
  readOnly: boolean;
  onCommit(v: string | null): void;
  className: string;
}) {
  const [filled, setFilled] = useState(!!value);
  return (
    <span className="group/date relative flex min-w-0 items-center">
      <input
        type="date"
        aria-label={label}
        defaultValue={value ?? ''}
        readOnly={readOnly}
        onChange={(e) => setFilled(!!e.target.value)}
        onBlur={(e) => !readOnly && e.target.value !== (value ?? '') && onCommit(e.target.value || null)}
        className={`${className} ${filled ? '' : 'text-transparent focus:text-ink'}`}
      />
      {!filled && (
        <span
          aria-hidden="true"
          className="pointer-events-none absolute inset-y-0 left-1 flex items-center font-normal text-mute group-focus-within/date:hidden"
        >
          {placeholder}
        </span>
      )}
    </span>
  );
}

function IssueLink({
  issueRef,
}: {
  issueRef: {
    key: string;
    title: string;
    state: IssueDetail['state'];
    type: IssueType;
  };
}) {
  const navigate = useNavigate();
  return (
    <button
      type="button"
      onClick={() =>
        void navigate({
          to: '.',
          search: (prev: Record<string, unknown>) => ({
            ...prev,
            issue: issueRef.key,
          }),
        })
      }
      className="flex h-7 min-w-0 items-center gap-2 rounded-r1 px-1.5 text-left hover:bg-sel"
    >
      <StatusRing state={issueRef.state} />
      <span className="font-mono text-sm text-mute">{issueRef.key}</span>
      <TypeTag type={issueRef.type} />
      <span data-sensitive className="truncate">{issueRef.title}</span>
    </button>
  );
}

const relationKinds: RelationKind[] = ['blocks', 'blockedBy', 'relates', 'duplicates', 'duplicatedBy'];

/** Problem codes adding a relation answers with, each with its own message under `errors.relation`. */
const relationErrors: Record<string, string> = {
  issue_not_found: 'errors.relation.unknownKey',
  invalid_relation: 'errors.relation.self',
  relation_exists: 'errors.relation.exists',
};

function Relations({ workspace, issue }: { workspace: string; issue: IssueDetail }) {
  const { t } = useTranslation();
  const [kind, setKind] = useState<RelationKind>('relates');
  // The key the last add was for, so its error names it even after the box is cleared.
  const [target, setTarget] = useState('');
  /** Both ends show it. */
  const between = (other: string | undefined): Change[] => [issue.key, ...(other ? [other] : [])].map((key) => ({ kind: 'relation', key }));
  const add = useChange(addIssueRelationMutation(), ({ body }, added) => between(added?.issue.key ?? body.target));
  const failed = add.error ? (relationErrors[(add.error as { code?: string }).code ?? ''] ?? 'errors.relationFailed') : null;
  const remove = useChange(removeIssueRelationMutation(), ({ path }) => between(issue.relations.find((r) => r.id === path.relationId)?.issue.key));
  const related = new Set([issue.key, ...issue.relations.map((r) => r.issue.key)]);

  return (
    <section className="flex flex-col gap-1" aria-label={t('issue.relations')}>
      {issue.splitFrom && (
        <div className="flex min-h-[var(--row)] items-center gap-2">
          <span className="w-36 shrink-0 text-sm text-mute">{t('issue.splitFrom')}</span>
          <IssueLink issueRef={issue.splitFrom} />
        </div>
      )}
      {issue.continuedIn && (
        <div className="flex min-h-[var(--row)] items-center gap-2">
          <span className="w-36 shrink-0 text-sm text-mute">{t('issue.continuedIn')}</span>
          <IssueLink issueRef={issue.continuedIn} />
        </div>
      )}
      {issue.relations.map((r) => (
        <div key={r.id} className="group flex min-h-[var(--row)] items-center gap-2">
          <span className="flex w-36 shrink-0 items-center gap-1.5 text-sm text-mute">
            {relationIcon[r.type]}
            {t(`relation.${r.type}`)}
          </span>
          <IssueLink issueRef={r.issue} />
          <button
            type="button"
            onClick={() =>
              remove.mutate({
                path: { workspace, key: issue.key, relationId: r.id },
              })
            }
            className="ml-auto rounded-r1 p-1 text-mute opacity-0 group-hover:opacity-100 hover:text-bad focus:opacity-100"
            aria-label={t('issue.removeRelation', { key: r.issue.key })}
          >
            <X size={14} strokeWidth={1.5} />
          </button>
        </div>
      ))}
      {!issue.splitFrom && !issue.continuedIn && issue.relations.length === 0 && <p className="text-mute">{t('issue.noRelations')}</p>}
      <div className="mt-2 flex flex-wrap items-start gap-2">
        <Picker
          label={t('issue.relationType')}
          placeholder={t('picker.relation')}
          options={relationKinds.map((k) => ({
            value: k,
            label: t(`relation.${k}`),
            icon: relationFormIcon[k],
          }))}
          selected={[kind]}
          onPick={(v) => {
            add.reset();
            setKind(v as RelationKind);
          }}
          className="h-[var(--control)] bg-sunk px-2.5 hover:bg-sel aria-expanded:bg-sel"
        >
          {relationFormIcon[kind]}
          {t(`relation.${kind}`)}
          <ChevronDown size={14} strokeWidth={1.5} aria-hidden="true" className="text-mute" />
        </Picker>
        <RelationSearch
          workspace={workspace}
          projectKey={issue.projectKey}
          exclude={related}
          error={failed && t(failed as 'errors.relationFailed', { key: target })}
          onType={() => add.reset()}
          onPick={(key) => {
            setTarget(key.toUpperCase());
            add.mutate({
              path: { workspace, key: issue.key },
              body: { type: kind, target: key },
            });
          }}
        />
      </div>
    </section>
  );
}

/**
 * Finds the issue to relate by key or title with the search the palette uses (task 009), and shows each hit as the
 * list does: status ring, key, type and title. Enter on text with no hit still tries it as a key, so the server says
 * why it can't be related. Digits alone search this project's key.
 */
function RelationSearch({
  workspace,
  projectKey,
  exclude,
  error,
  onType,
  onPick,
}: {
  workspace: string;
  projectKey: string;
  exclude: Set<string>;
  error: string | null;
  onType(): void;
  onPick(key: string): void;
}) {
  const { t } = useTranslation();
  const id = useId();
  const [text, setText] = useState('');
  const [open, setOpen] = useState(false);
  const [active, setActive] = useState(0);
  const [search, setSearch] = useState('');
  useEffect(() => {
    const timer = setTimeout(() => setSearch(text.trim()), 150);
    return () => clearTimeout(timer);
  }, [text]);
  const digits = /^\d+$/.test(search);
  const q = digits ? `${projectKey}-${search}` : search;
  const enabled = digits || search.length >= 2;
  const { data, isFetching, isPlaceholderData } = useQuery({
    ...listIssuesOptions({ path: { workspace }, query: { q, limit: 8 } }),
    enabled,
    placeholderData: keepPreviousData,
  });
  const typed = text.trim();
  const hits = enabled ? (data?.items ?? []).filter((i) => !exclude.has(i.key)) : [];
  // Hits for an older query (still typing, or kept while the new one loads) are shown but never picked by Enter.
  const fresh = search === typed && !isPlaceholderData && !isFetching;
  const shown = open && typed !== '' && enabled;
  const current = Math.min(active, Math.max(hits.length - 1, 0));
  const choose = (key: string) => {
    onPick(key);
    setText('');
    setSearch('');
    setOpen(false);
  };

  return (
    <div className="relative flex min-w-52 flex-1 flex-col gap-1">
      <div className="relative">
        <Search size={14} strokeWidth={1.5} aria-hidden="true" className="pointer-events-none absolute top-1/2 left-2.5 -translate-y-1/2 text-mute" />
        <input
          role="combobox"
          aria-expanded={shown}
          aria-controls={`${id}-list`}
          aria-autocomplete="list"
          aria-activedescendant={shown && hits.length ? `${id}-${current}` : undefined}
          aria-label={t('issue.relationTarget')}
          aria-invalid={error ? true : undefined}
          aria-describedby={error ? `${id}-error` : `${id}-hint`}
          placeholder={t('issue.relationSearch')}
          value={text}
          onChange={(e) => {
            onType();
            setText(e.target.value);
            setActive(0);
            setOpen(true);
          }}
          onFocus={() => setOpen(true)}
          onBlur={() => setOpen(false)}
          onKeyDown={(e) => {
            if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
              e.preventDefault();
              setOpen(true);
              if (hits.length) setActive((current + (e.key === 'ArrowDown' ? 1 : hits.length - 1)) % hits.length);
            } else if (e.key === 'Enter') {
              e.preventDefault();
              const hit = shown && fresh ? hits[current] : undefined;
              if (hit) choose(hit.key);
              else if (/^\d+$/.test(typed)) choose(`${projectKey}-${typed}`);
              else if (/^[a-z][a-z0-9]*-\d+$/i.test(typed)) choose(typed);
            } else if (e.key === 'Escape' && shown) {
              // Closes the list, not the panel.
              e.preventDefault();
              e.stopPropagation();
              setOpen(false);
            }
          }}
          className="h-[var(--control)] w-full rounded-r1 border border-line bg-panel pr-2.5 pl-8 focus:border-transparent focus:outline-2 focus:-outline-offset-1 focus:outline-acc"
        />
        {shown && (
          <ul
            id={`${id}-list`}
            role="listbox"
            aria-label={t('issue.relationTarget')}
            className="absolute inset-x-0 top-full z-20 mt-1 max-h-80 overflow-auto rounded-r2 border border-line bg-panel p-1 shadow-float"
          >
            {hits.map((hit, i) => (
              <li
                key={hit.key}
                id={`${id}-${i}`}
                role="option"
                aria-selected={i === current}
                onMouseDown={(e) => {
                  // Before the input's blur closes the list.
                  e.preventDefault();
                  choose(hit.key);
                }}
                onMouseMove={() => setActive(i)}
                className="flex h-[var(--row)] cursor-pointer items-center gap-2 rounded-r1 px-2 aria-selected:bg-sel"
              >
                <StatusRing state={hit.state} />
                <span className="shrink-0 font-mono text-sm text-mute">
                  <Highlight text={hit.key} query={q.toLowerCase()} />
                </span>
                <TypeTag type={hit.type} />
                <span data-sensitive className="min-w-0 truncate">
                  <Highlight text={hit.title} query={search.toLowerCase()} />
                </span>
              </li>
            ))}
            {hits.length === 0 && (
              <li className="px-2 py-1.5 text-sm text-mute" aria-live="polite">
                {!fresh ? t('common.loading') : t('issue.relationNone', { text: text.trim() })}
              </li>
            )}
          </ul>
        )}
      </div>
      {error ? (
        <p id={`${id}-error`} role="alert" className="text-sm text-bad">
          {error}
        </p>
      ) : (
        <p id={`${id}-hint`} className="text-sm text-mute">
          {t('issue.relationHint')}
        </p>
      )}
    </div>
  );
}
