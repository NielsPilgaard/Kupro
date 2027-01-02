import type { QueryClient } from '@tanstack/react-query';
import { createRootRouteWithContext, createRoute, createRouter, redirect } from '@tanstack/react-router';
import { AppShell } from './app/AppShell';
import { AuthedLayout } from './app/AuthedLayout';
import { AiSettingsPage } from './features/ai/AiSettingsPage';
import { callbackPath, completeSignIn, getSession, signIn } from './auth/auth';
import { FeedbackSettingsPage } from './features/feedback/FeedbackSettingsPage';
import { FeedbackEmailsPage } from './features/feedback/FeedbackEmailsPage';
import { InstallGuidePage } from './features/feedback/InstallGuidePage';
import { ImportPage, ImportsPage } from './features/imports/ImportsPage';
import { ImportWizardPage, type WizardSearch } from './features/imports/ImportWizard';
import type { StepId } from './features/imports/wizard';
import { MyIssuesPage, ProjectIssuesPage, SearchIssuesPage, type View } from './features/issues/IssuePages';
import { MembersPage } from './features/members/MembersPage';
import { OperatorPage } from './features/operator/OperatorPage';
import { operatorViews, type OperatorView } from './features/operator/views';
import { BetaInvitePage } from './features/beta/BetaInvitePage';
import { AgentsPage, ExportsPage, ProfilePage, SettingsPage, VoicePage } from './features/settings/SettingsPage';
import { WorkspaceSettingsPage } from './features/settings/WorkspaceSettingsPage';
import { MyTimePage, type TimeSearch } from './features/time/MyTimePage';
import { isCalendarDay } from './lib/time';
import { TeamTimePage } from './features/time/TeamTimePage';
import { PlanPage, type Zoom } from './features/plan/PlanPage';
import { SprintReportPage } from './features/sprints/SprintReportPage';
import { SprintsPage } from './features/sprints/SprintsPage';
import { HomePage, NewProjectPage, WorkspaceIndexPage } from './features/workspace/WorkspacePages';
import { AuthCallbackError } from './routes/AuthCallbackError';
import { NotFound } from './routes/NotFound';
import { RootLayout } from './routes/RootLayout';

export interface RouterContext {
  queryClient: QueryClient;
}

/**
 * `?issue=KUP-12` opens the detail panel over whatever view is showing, so every issue view is linkable;
 * `?meeting=<id>` opens the meeting agent's panel (task 015) the same way.
 */
const withIssue = (search: Record<string, unknown>): { issue?: string; meeting?: string } => ({
  ...(typeof search.issue === 'string' ? { issue: search.issue } : {}),
  ...(typeof search.meeting === 'string' ? { meeting: search.meeting } : {}),
});

const rootRoute = createRootRouteWithContext<RouterContext>()({
  component: RootLayout,
  notFoundComponent: NotFound,
});

const callbackRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: callbackPath,
  beforeLoad: async () => {
    const returnTo = await completeSignIn();
    throw redirect({ href: returnTo, replace: true });
  },
  errorComponent: AuthCallbackError,
});

/** The feedback button's install steps, sent to whoever edits a site (task 047): public, as they hold no secret. */
const installGuideRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/install/$key',
  component: InstallGuidePage,
  validateSearch: (search: Record<string, unknown>): { site?: string } => (typeof search.site === 'string' ? { site: search.site } : {}),
});

/** The links in status emails (task 047 §3): public, as whoever sends feedback has no account here. */
const withToken = (search: Record<string, unknown>): { token?: string } => (typeof search.token === 'string' ? { token: search.token } : {});
const feedbackConfirmRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/feedback-emails/confirm',
  component: () => <FeedbackEmailsPage step="confirm" />,
  validateSearch: withToken,
});
const feedbackStopRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/feedback-emails/stop',
  component: () => <FeedbackEmailsPage step="stop" />,
  validateSearch: withToken,
});

/** Everything under this layout requires a Keycloak session. */
const authedRoute = createRoute({
  getParentRoute: () => rootRoute,
  id: 'authed',
  component: AuthedLayout,
  beforeLoad: async ({ location }) => {
    const session = (await getSession()) ?? (await signIn(location.href));
    return { session };
  },
});

/** `?invite=<member id>`: the link in an invite email. */
const homeRoute = createRoute({
  getParentRoute: () => authedRoute,
  path: '/',
  component: HomePage,
  validateSearch: (search: Record<string, unknown>): { invite?: string } => (typeof search.invite === 'string' ? { invite: search.invite } : {}),
});
const settingsRoute = createRoute({ getParentRoute: () => authedRoute, path: '/settings', component: SettingsPage });
/** The link in a beta invite email (task 040). */
const betaInviteRoute = createRoute({
  getParentRoute: () => authedRoute,
  path: '/beta/invite',
  component: BetaInvitePage,
  validateSearch: (search: Record<string, unknown>): { token?: string } => (typeof search.token === 'string' ? { token: search.token } : {}),
});
/** Kupro's staff (task 040); the API refuses everyone else. */
const operatorRoute = createRoute({
  getParentRoute: () => authedRoute,
  path: '/operator',
  component: OperatorPage,
  validateSearch: (search: Record<string, unknown>): { view?: OperatorView } =>
    operatorViews.includes(search.view as OperatorView) ? { view: search.view as OperatorView } : {},
});

const workspaceRoute = createRoute({ getParentRoute: () => authedRoute, path: '/w/$workspace', component: AppShell });
const workspaceIndexRoute = createRoute({ getParentRoute: () => workspaceRoute, path: '/', component: WorkspaceIndexPage });
const newProjectRoute = createRoute({ getParentRoute: () => workspaceRoute, path: '/new-project', component: NewProjectPage });
const membersRoute = createRoute({ getParentRoute: () => workspaceRoute, path: '/members', component: MembersPage });
const aiSettingsRoute = createRoute({ getParentRoute: () => workspaceRoute, path: '/settings/ai', component: AiSettingsPage });
const feedbackSettingsRoute = createRoute({ getParentRoute: () => workspaceRoute, path: '/settings/feedback', component: FeedbackSettingsPage });
const profileRoute = createRoute({ getParentRoute: () => workspaceRoute, path: '/settings/profile', component: ProfilePage });
const agentsRoute = createRoute({ getParentRoute: () => workspaceRoute, path: '/settings/agents', component: AgentsPage });
const voiceRoute = createRoute({ getParentRoute: () => workspaceRoute, path: '/settings/voice', component: VoicePage });
const exportsRoute = createRoute({ getParentRoute: () => workspaceRoute, path: '/settings/exports', component: ExportsPage });
const importsRoute = createRoute({ getParentRoute: () => workspaceRoute, path: '/imports', component: ImportsPage });
const wizardSearch = (search: Record<string, unknown>): WizardSearch => ({
  ...(typeof search.step === 'string' ? { step: search.step as StepId } : {}),
  ...(typeof search.run === 'string' ? { run: search.run } : {}),
  ...(typeof search.total === 'number' ? { total: search.total } : {}),
  ...(search.first === true ? { first: true } : {}),
});
const newImportRoute = createRoute({ getParentRoute: () => workspaceRoute, path: '/imports/new', component: ImportWizardPage, validateSearch: wizardSearch });
const importSetupRoute = createRoute({
  getParentRoute: () => workspaceRoute,
  path: '/imports/$importId/setup',
  component: ImportWizardPage,
  validateSearch: wizardSearch,
});
const importRoute = createRoute({
  getParentRoute: () => workspaceRoute,
  path: '/imports/$importId',
  component: ImportPage,
  validateSearch: (search: Record<string, unknown>): { tab?: 'runs' | 'conflicts' | 'people'; undo?: boolean; issue?: string; meeting?: string } => ({
    ...(search.tab === 'runs' || search.tab === 'conflicts' || search.tab === 'people' ? { tab: search.tab } : {}),
    ...(search.undo === true ? { undo: true } : {}),
    ...withIssue(search),
  }),
});
const myIssuesRoute = createRoute({
  getParentRoute: () => workspaceRoute,
  path: '/my-issues',
  component: MyIssuesPage,
  validateSearch: withIssue,
});
const searchIssuesRoute = createRoute({
  getParentRoute: () => workspaceRoute,
  path: '/issues',
  component: SearchIssuesPage,
  validateSearch: (search: Record<string, unknown>): { q?: string; issue?: string; meeting?: string } => ({
    ...(typeof search.q === 'string' ? { q: search.q } : {}),
    ...withIssue(search),
  }),
});
const sprintsRoute = createRoute({
  getParentRoute: () => workspaceRoute,
  path: '/sprints',
  component: SprintsPage,
  validateSearch: (search: Record<string, unknown>): { project?: string; issue?: string; meeting?: string } => ({
    ...(typeof search.project === 'string' ? { project: search.project } : {}),
    ...withIssue(search),
  }),
});
const sprintReportRoute = createRoute({
  getParentRoute: () => workspaceRoute,
  path: '/sprints/$sprintId',
  component: SprintReportPage,
  validateSearch: withIssue,
});
const planRoute = createRoute({
  getParentRoute: () => workspaceRoute,
  path: '/plan',
  component: PlanPage,
  // Horizon, zoom and projects live in the URL (docs/delivery-plan.md: no plan entity).
  validateSearch: (search: Record<string, unknown>): { from?: string; to?: string; zoom?: Zoom; project?: string; epic?: string; issue?: string; meeting?: string } => ({
    ...(typeof search.from === 'string' ? { from: search.from } : {}),
    ...(typeof search.to === 'string' ? { to: search.to } : {}),
    ...(search.zoom === 'month' || search.zoom === 'quarter' || search.zoom === 'year' ? { zoom: search.zoom } : {}),
    ...(typeof search.project === 'string' ? { project: search.project } : {}),
    ...(typeof search.epic === 'string' ? { epic: search.epic } : {}),
    ...withIssue(search),
  }),
});
/** `?week=` is any day of the week shown; the pages clamp it to this week at the latest. */
const timeSearch = (search: Record<string, unknown>): TimeSearch => ({
  ...(typeof search.week === 'string' && isCalendarDay(search.week) ? { week: search.week } : {}),
  ...withIssue(search),
});
const myTimeRoute = createRoute({ getParentRoute: () => workspaceRoute, path: '/time', component: MyTimePage, validateSearch: timeSearch });
const teamTimeRoute = createRoute({ getParentRoute: () => workspaceRoute, path: '/team-time', component: TeamTimePage, validateSearch: timeSearch });
const workspaceSettingsRoute = createRoute({ getParentRoute: () => workspaceRoute, path: '/settings', component: WorkspaceSettingsPage });
const projectRoute = createRoute({
  getParentRoute: () => workspaceRoute,
  path: '/p/$project',
  component: ProjectIssuesPage,
  validateSearch: (search: Record<string, unknown>): { view: View; assignee?: string; issue?: string; meeting?: string } => ({
    view: (search.view === 'board' ? 'board' : 'list') as View,
    // "Filter by Anna" from voice control (task 036): a member id.
    ...(typeof search.assignee === 'string' ? { assignee: search.assignee } : {}),
    ...withIssue(search),
  }),
});

const routeTree = rootRoute.addChildren([
  callbackRoute,
  installGuideRoute,
  feedbackConfirmRoute,
  feedbackStopRoute,
  authedRoute.addChildren([
    homeRoute,
    settingsRoute,
    betaInviteRoute,
    operatorRoute,
    workspaceRoute.addChildren([
      workspaceIndexRoute,
      newProjectRoute,
      membersRoute,
      aiSettingsRoute,
      feedbackSettingsRoute,
      profileRoute,
      agentsRoute,
      voiceRoute,
      exportsRoute,
      importsRoute,
      newImportRoute,
      importSetupRoute,
      importRoute,
      myIssuesRoute,
      searchIssuesRoute,
      sprintsRoute,
      sprintReportRoute,
      planRoute,
      myTimeRoute,
      teamTimeRoute,
      workspaceSettingsRoute,
      projectRoute,
    ]),
  ]),
]);

export function createAppRouter(queryClient: QueryClient) {
  return createRouter({ routeTree, context: { queryClient }, defaultPreload: 'intent' });
}

declare module '@tanstack/react-router' {
  interface Register {
    router: ReturnType<typeof createAppRouter>;
  }
}
