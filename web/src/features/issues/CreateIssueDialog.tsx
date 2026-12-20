import { useQuery } from '@tanstack/react-query';
import { useNavigate, useParams } from '@tanstack/react-router';
import { Hourglass, IterationCw, Tag, X } from 'lucide-react';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { listLabelsOptions, listProjectsOptions, listSprintsOptions } from '../../api/gen/@tanstack/react-query.gen';
import type { IssuePriority, IssueState, IssueType } from '../../api/gen/types.gen';
import { isAssignable, useCreateIssue, useMembers } from '../../api/issues';
import { useUi } from '../../app/UiContext';
import { Picker } from '../../components/Picker';
import { Avatar, Button, LabelPill, PriorityIcon, StatusRing, TypeIcon } from '../../components/ui';
import { priorities, projectColorClass, states, types } from '../../lib/issues';

/** A chip with a value; unset ones are dashed and quiet (task 046, prototype 05). */
const chip = 'h-[var(--control)] border border-line bg-panel px-2.5 hover:bg-sel aria-expanded:bg-sel';
const unset = `${chip} border-dashed text-mute`;
const NONE = 'none';

/**
 * `C` anywhere: title first, Enter creates, Ctrl+Enter from any field. Esc cancels. Properties are chips that show
 * their value with the same icon and colour as the board, so the dialog reads at a glance (task 046, prototype 05).
 */
export function CreateIssueDialog({ workspace }: { workspace: string }) {
  const { t } = useTranslation();
  const ui = useUi();
  const navigate = useNavigate();
  const params = useParams({ strict: false }) as { project?: string };
  const { data: projects } = useQuery(listProjectsOptions({ path: { workspace } }));
  const { data: members } = useMembers(workspace);
  const create = useCreateIssue(workspace);
  const dialog = useRef<HTMLDialogElement>(null);
  const titleInput = useRef<HTMLInputElement>(null);

  const [title, setTitle] = useState('');
  // Empty means "the project you're looking at" (or the first one).
  const [chosenProject, setProject] = useState('');
  // A voice request names its project: it replaces a pick left from an earlier, cancelled dialog.
  const [asked, setAsked] = useState(ui.createProject);
  if (asked !== ui.createProject) {
    setAsked(ui.createProject);
    if (ui.createProject) setProject('');
  }
  const project = chosenProject || ui.createProject || params.project || projects?.[0]?.key || '';
  const [type, setType] = useState<IssueType>('task');
  const [state, setState] = useState<IssueState>('todo');
  const [priority, setPriority] = useState<IssuePriority>('none');
  const [assignee, setAssignee] = useState('');
  const [sprint, setSprint] = useState('');
  // A sprint belongs to one project: whatever changes the project drops it, as the project picker does.
  const [sprintProject, setSprintProject] = useState(project);
  if (sprintProject !== project) {
    setSprintProject(project);
    setSprint('');
  }
  const [labels, setLabels] = useState<string[]>([]);
  const [effort, setEffort] = useState('');
  const [description, setDescription] = useState('');
  const [more, setMore] = useState(false);

  const open = ui.createOpen;
  const { data: knownLabels } = useQuery({
    ...listLabelsOptions({ path: { workspace } }),
    enabled: open,
  });
  const { data: sprints } = useQuery({
    ...listSprintsOptions({
      path: { workspace },
      query: { project, state: ['planned', 'active'] },
    }),
    enabled: open && !!project,
  });

  useEffect(() => {
    if (open) {
      dialog.current?.showModal();
    } else {
      dialog.current?.close();
    }
  }, [open]);

  const reset = () => {
    setTitle('');
    setDescription('');
    setLabels([]);
    setType('task');
    setState('todo');
    setPriority('none');
    setAssignee('');
    setSprint('');
    setEffort('');
    setProject('');
    setMore(false);
  };

  const hours = effort.trim() === '' ? null : Number(effort.replace(',', '.'));
  const effortValid = hours === null || (Number.isFinite(hours) && hours >= 0);

  const submit = () => {
    if (!title.trim() || !project || !effortValid || create.isPending) return;
    const sent = { title, description };
    create.mutate(
      {
        path: { workspace },
        body: {
          project,
          title: title.trim(),
          type,
          state,
          priority,
          assignee: assignee || null,
          description: description || null,
          labels,
          sprint: sprint || null,
          effort: hours,
        },
      },
      {
        onSuccess: (issue) => {
          if (more) {
            // Create more: the properties stay for the next one, the text starts over unless it was edited meanwhile.
            setTitle((cur) => (cur === sent.title ? '' : cur));
            setDescription((cur) => (cur === sent.description ? '' : cur));
            titleInput.current?.focus();
            return;
          }
          ui.setActiveKey(issue.key);
          void navigate({
            to: '.',
            search: (prev: Record<string, unknown>) => ({
              ...prev,
              issue: issue.key,
            }),
          });
        },
      },
    );
    if (more) return;
    reset();
    ui.setCreateOpen(false);
  };

  const current = projects?.find((p) => p.key === project);
  const person = members?.find((m) => m.id === assignee);
  const currentSprint = sprints?.find((s) => s.id === sprint);
  const labelNames = [...new Set([...labels, ...(knownLabels ?? []).map((l) => l.name)])];

  return (
    <dialog
      ref={dialog}
      aria-label={t('issue.new')}
      onClose={() => {
        setMore(false);
        ui.setCreateOpen(false);
      }}
      onKeyDown={(e) => {
        // The shell's global Esc handler prevents the default, which would swallow the dialog's own cancel.
        if (e.key === 'Escape') {
          e.preventDefault();
          ui.setCreateOpen(false);
        }
        if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) {
          e.preventDefault();
          submit();
        }
      }}
      // Visible overflow: a chip's picker may reach past the dialog's bottom edge.
      className="m-auto mt-16 w-[min(calc(var(--text-base)*48),calc(100%-24px))] overflow-visible rounded-r2 border border-line bg-panel p-0 text-ink shadow-float backdrop:bg-scrim max-sm:mt-6"
    >
      {projects?.length === 0 ? (
        <p className="p-4 text-mute">{t('issue.needProject')}</p>
      ) : (
        <form
          method="dialog"
          className="flex flex-col"
          onSubmit={(e) => {
            e.preventDefault();
            submit();
          }}
        >
          <header className="flex items-center gap-2 px-4 pt-3.5">
            <Picker
              label={t('issue.project')}
              placeholder={t('picker.project')}
              options={(projects ?? []).map((p) => ({
                value: p.key,
                label: p.name,
                hint: p.key,
                icon: <ProjectSquare color={p.color} />,
              }))}
              selected={[project]}
              onPick={(v) => {
                setProject(v);
                setSprint('');
              }}
              className={chip}
            >
              {current && <ProjectSquare color={current.color} />}
              <span data-sensitive className="truncate">{current?.name ?? project}</span>
            </Picker>
            <span className="text-mute" aria-hidden="true">
              ›
            </span>
            <span className="truncate font-semibold">{t('issue.new')}</span>
            <button
              type="button"
              onClick={() => ui.setCreateOpen(false)}
              className="ml-auto rounded-r1 p-1 text-mute hover:bg-sel hover:text-ink"
              aria-label={t('common.close')}
            >
              <X size={16} strokeWidth={1.5} />
            </button>
          </header>
          <div className="flex flex-col gap-3 px-4 py-3">
            <input
              ref={titleInput}
              autoFocus
              value={title}
              onChange={(e) => setTitle(e.target.value)}
              placeholder={t('issue.titlePlaceholder')}
              aria-label={t('issue.title')}
              className="h-10 bg-transparent font-display text-lg font-bold outline-none focus-visible:outline-none"
            />
            <textarea
              value={description}
              onChange={(e) => setDescription(e.target.value)}
              placeholder={t('issue.descriptionPlaceholder')}
              aria-label={t('issue.description')}
              rows={4}
              className="field-sizing-content max-h-[40vh] min-h-24 resize-none bg-transparent text-md outline-none focus-visible:outline-none"
            />
            <div role="group" aria-label={t('issue.properties')} className="flex flex-wrap gap-1.5">
              <Picker
                label={t('issue.state')}
                placeholder={t('palette.placeholder.state')}
                options={states.map((x, i) => ({
                  value: x,
                  label: t(`state.${x}`),
                  icon: <StatusRing state={x} />,
                  key: String(i + 1),
                }))}
                selected={[state]}
                onPick={(v) => setState(v as IssueState)}
                className={chip}
              >
                <StatusRing state={state} />
                {t(`state.${state}`)}
              </Picker>
              <Picker
                label={t('issue.priority')}
                placeholder={t('palette.placeholder.priority')}
                options={priorities.map((x, i) => ({
                  value: x,
                  label: t(`priority.${x}`),
                  icon: <PriorityIcon priority={x} />,
                  key: String((i + 1) % 5),
                }))}
                selected={[priority]}
                onPick={(v) => setPriority(v as IssuePriority)}
                className={priority === 'none' ? unset : chip}
              >
                <PriorityIcon priority={priority} />
                {priority === 'none' ? t('issue.priority') : t(`priority.${priority}`)}
              </Picker>
              <Picker
                label={t('issue.assignee')}
                placeholder={t('palette.placeholder.assign')}
                options={[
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
                ]}
                selected={[assignee || NONE]}
                onPick={(v) => setAssignee(v === NONE ? '' : v)}
                className={person ? chip : unset}
              >
                <Avatar member={person ? { id: person.id, name: person.name, kind: person.kind } : null} size={20} />
                <span data-sensitive>{person?.name ?? t('issue.assignee')}</span>
              </Picker>
              <Picker
                label={t('issue.type')}
                placeholder={t('picker.type')}
                options={types.map((x) => ({
                  value: x,
                  label: t(`type.${x}`),
                  icon: <TypeIcon type={x} />,
                }))}
                selected={[type]}
                onPick={(v) => setType(v as IssueType)}
                className={chip}
              >
                <TypeIcon type={type} />
                {t(`type.${type}`)}
              </Picker>
              <Picker
                label={t('issue.sprint')}
                placeholder={t('picker.sprint')}
                options={[
                  {
                    value: NONE,
                    label: t('issue.noSprint'),
                    icon: <SprintIcon />,
                  },
                  ...(sprints ?? []).map((s) => ({
                    value: s.id,
                    label: s.name,
                    icon: <SprintIcon active={s.state === 'active'} />,
                    hint: s.state === 'active' ? t('sprint.active') : undefined,
                  })),
                ]}
                selected={[sprint || NONE]}
                onPick={(v) => setSprint(v === NONE ? '' : v)}
                className={currentSprint ? chip : unset}
              >
                <SprintIcon active={currentSprint?.state === 'active'} />
                <span data-sensitive>{currentSprint?.name ?? t('issue.sprint')}</span>
              </Picker>
              <Picker
                multi
                label={t('issue.labels')}
                placeholder={t('palette.placeholder.label')}
                options={labelNames.map((name) => ({
                  value: name,
                  label: name,
                  icon: <LabelDot name={name} />,
                }))}
                selected={labels}
                onPick={(v) => setLabels((ls) => (ls.includes(v) ? ls.filter((l) => l !== v) : [...ls, v]))}
                onCreate={(name) => setLabels((ls) => (ls.includes(name) ? ls : [...ls, name]))}
                className={labels.length ? chip : unset}
              >
                {labels.length === 0 ? (
                  <>
                    <Tag size={14} strokeWidth={1.5} aria-hidden="true" />
                    {t('issue.labels')}
                  </>
                ) : (
                  labels.map((l) => <LabelPill key={l} name={l} />)
                )}
              </Picker>
              <label className={`flex items-center gap-1.5 rounded-r1 ${effort ? chip : unset} focus-within:outline-2 focus-within:outline-acc`}>
                <Hourglass size={14} strokeWidth={1.5} aria-hidden="true" className="shrink-0" />
                <input
                  inputMode="decimal"
                  value={effort}
                  onChange={(e) => setEffort(e.target.value)}
                  placeholder={t('issue.estimate')}
                  aria-label={t('issue.effort')}
                  aria-invalid={effortValid ? undefined : true}
                  className="w-[5.5em] bg-transparent font-mono text-ink tabular-nums outline-none placeholder:font-sans placeholder:text-mute focus-visible:outline-none aria-invalid:text-bad"
                />
                {effort && <span className="text-mute">{t('issue.hoursUnit')}</span>}
              </label>
            </div>
            <p className="text-sm text-mute">
              {t(`type.${type}`)}: {t(`typeHint.${type}`)}
            </p>
          </div>
          <footer className="flex flex-wrap items-center gap-2 border-t border-line px-4 py-3">
            <label className="flex items-center gap-2 text-sm text-mute">
              <input type="checkbox" checked={more} onChange={(e) => setMore(e.target.checked)} />
              {t('issue.createMore')}
            </label>
            <span className="ml-auto" />
            <Button variant="ghost" onClick={() => ui.setCreateOpen(false)}>
              {t('common.cancel')}
            </Button>
            <Button variant="primary" type="submit" disabled={!title.trim() || !effortValid}>
              {t('issue.create')} <kbd className="border-on-acc/40 text-on-acc/80 max-sm:hidden">Ctrl ↵</kbd>
            </Button>
          </footer>
        </form>
      )}
    </dialog>
  );
}

function ProjectSquare({ color }: { color: keyof typeof projectColorClass }) {
  return <span className={`size-2.5 shrink-0 rounded-[2px] ${projectColorClass[color]}`} aria-hidden="true" />;
}

function LabelDot({ name }: { name: string }) {
  return <span className={`size-2 rounded-full ${name === 'bug' ? 'bg-bad' : 'bg-mute'}`} />;
}

function SprintIcon({ active = false }: { active?: boolean }) {
  return <IterationCw size={14} strokeWidth={1.5} aria-hidden="true" className={active ? 'text-acc-ink' : 'text-mute'} />;
}
