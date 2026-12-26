import { useQuery } from '@tanstack/react-query';
import { Link, useNavigate, useParams, useSearch } from '@tanstack/react-router';
import { UsersRound } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { getMeOptions, getProjectOptions } from '../../api/gen/@tanstack/react-query.gen';
import { isBadSearch, useAllIssues, useIssues } from '../../api/issues';
import { useStartMeeting } from '../../api/meetings';
import { Topbar } from '../../app/AppShell';
import { Button } from '../../components/ui';
import { Board } from './Board';
import { IssueList } from './IssueList';
import { MyIssues } from './MyIssues';

export type View = 'list' | 'board';

/** Project issues as list or board; the view lives in the URL so it survives reloads and links. */
export function ProjectIssuesPage() {
  const { t } = useTranslation();
  const { workspace, project } = useParams({ strict: false }) as { workspace: string; project: string };
  const { view = 'list', assignee } = useSearch({ strict: false }) as { view?: View; assignee?: string };
  const { data: info } = useQuery(getProjectOptions({ path: { workspace, key: project } }));
  const filters = { project: [project], ...(assignee ? { assignee } : {}) };

  const tabs = (
    <div role="tablist" aria-label={t('views.label')} className="flex rounded-r1 bg-sunk p-0.5">
      {(['list', 'board'] as const).map((v) => (
        <Link
          key={v}
          role="tab"
          aria-selected={view === v}
          to="."
          search={(prev: Record<string, unknown>) => ({ ...prev, view: v })}
          className={`h-6 rounded-[4px] px-3 leading-6 ${view === v ? 'bg-panel font-semibold shadow-sm' : 'text-mute hover:text-ink'}`}
        >
          {t(`views.${v}`)}
        </Link>
      ))}
    </div>
  );

  return (
    <>
      <Topbar crumbs={[info?.name ?? project, t('views.issues')]} tabs={tabs} actions={<StartMeetingButton workspace={workspace} project={project} />} />
      <main className="min-h-0 flex-1 overflow-auto">
        {view === 'board' ? (
          <Board workspace={workspace} filters={{ ...filters, sort: 'rank' }} />
        ) : (
          <IssueList workspace={workspace} filters={filters} emptyText={t('issue.emptyProject')} />
        )}
      </main>
    </>
  );
}

/** Starts a standup in the UI language and opens the meeting panel (task 015). */
function StartMeetingButton({ workspace, project }: { workspace: string; project: string }) {
  const { t, i18n } = useTranslation();
  const navigate = useNavigate();
  const start = useStartMeeting();
  const open = (id: string) => void navigate({ to: '.', search: (prev: Record<string, unknown>) => ({ ...prev, meeting: id }) });
  return (
    <Button
      disabled={start.isPending}
      aria-label={t('meeting.start')}
      title={t('meeting.start')}
      className="max-sm:px-2.5"
      onClick={() =>
        start.mutate(
          { path: { workspace }, body: { project, type: 'standup', language: i18n.language === 'da' ? 'da' : 'en' } },
          { onSuccess: (m) => open(m.id) },
        )
      }
    >
      <UsersRound size={16} strokeWidth={1.5} aria-hidden="true" />
      <span className="max-sm:hidden">{t('meeting.start')}</span>
    </Button>
  );
}

/** Issues of the whole workspace that match `?q=`, in the search syntax the CLI and MCP share: where the plan's milestones lead (task 063). */
export function SearchIssuesPage() {
  const { t } = useTranslation();
  const { workspace } = useParams({ strict: false }) as { workspace: string };
  const { q } = useSearch({ strict: false }) as { q?: string };
  const filters = q ? { q } : {};
  // The list's own probe, so this costs no request; a bad search says why instead of showing nothing.
  const { error, isLoadingError } = useIssues(workspace, { ...filters, limit: 1 });
  return (
    <>
      <Topbar crumbs={[t('views.issues')]} />
      {q && (
        <p data-sensitive className="border-b border-line bg-panel px-4 py-2 font-mono text-sm break-words text-mute">
          {q}
        </p>
      )}
      <main className="min-h-0 flex-1 overflow-auto">
        {/* A list on screen survives a failed refetch, unless its search stopped working: the milestone it names is gone. */}
        {isLoadingError || isBadSearch(error) ? (
          <p role="alert" data-sensitive className="p-8 text-center text-bad">
            {(error as { detail?: string }).detail ?? t('errors.loadFailed')}
          </p>
        ) : (
          <IssueList workspace={workspace} filters={filters} emptyText={t('issue.emptySearch')} />
        )}
      </main>
    </>
  );
}

export function MyIssuesPage() {
  const { t } = useTranslation();
  const { workspace } = useParams({ strict: false }) as { workspace: string };
  const { data: me } = useQuery(getMeOptions());
  const { data, isPending, isError, refetch } = useAllIssues(workspace, { assignee: 'me' });
  return (
    <>
      <Topbar crumbs={[t('nav.myIssues')]} />
      <main className="min-h-0 flex-1 overflow-auto">
        {isPending ? (
          <p className="p-8 text-center text-mute">{t('common.loading')}</p>
        ) : isError && !data ? (
          <div className="flex flex-col items-center gap-2 p-8 text-center">
            <p className="text-bad">{t('errors.loadFailed')}</p>
            <Button onClick={() => void refetch()}>{t('common.retry')}</Button>
          </div>
        ) : (
          <MyIssues workspace={workspace} issues={data?.items ?? []} emptyText={t('issue.emptyMine', { name: me?.displayName })} />
        )}
      </main>
    </>
  );
}
