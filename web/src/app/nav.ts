import { useQuery } from '@tanstack/react-query';
import type { LinkProps } from '@tanstack/react-router';
import { ArrowDownToLine, AudioLines, CalendarRange, CircleUser, Clock, Inbox, IterationCw, Settings, ShieldCheck, Users, UsersRound, type LucideIcon } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { getWorkspaceOptions, listProjectsOptions, listWorkspacesOptions } from '../api/gen/@tanstack/react-query.gen';
import { useIsOperator } from '../auth/roles';

export type NavLink = { key: string; label: string; icon: LucideIcon; link: LinkProps };

/**
 * Every place the workspace navigation links to, for the desktop sidebar and the phone tab bar alike (task 042), so
 * the two never disagree about what a role can reach.
 */
export function useNav(workspace: string) {
  const { t } = useTranslation();
  const { data: workspaces } = useQuery(listWorkspacesOptions());
  const { data: projects } = useQuery(listProjectsOptions({ path: { workspace } }));
  const { data: info } = useQuery(getWorkspaceOptions({ path: { workspace } }));
  const isOperator = useIsOperator();
  const params = { workspace };
  const role = info?.role;
  const time = !!info?.timeRegistration;

  const pages: NavLink[] = [
    { key: 'myIssues', label: t('nav.myIssues'), icon: Inbox, link: { to: '/w/$workspace/my-issues', params } },
    { key: 'plan', label: t('nav.plan'), icon: CalendarRange, link: { to: '/w/$workspace/plan', params } },
    { key: 'sprints', label: t('nav.sprints'), icon: IterationCw, link: { to: '/w/$workspace/sprints', params } },
  ];
  if (time && role !== 'guest') pages.push({ key: 'myTime', label: t('nav.myTime'), icon: Clock, link: { to: '/w/$workspace/time', params } });
  if (time && role === 'owner') pages.push({ key: 'teamTime', label: t('nav.teamTime'), icon: UsersRound, link: { to: '/w/$workspace/team-time', params } });

  const admin: NavLink[] = [{ key: 'members', label: t('nav.members'), icon: Users, link: { to: '/w/$workspace/members', params } }];
  if (info && role !== 'guest') admin.push({ key: 'ai', label: t('nav.ai'), icon: AudioLines, link: { to: '/w/$workspace/settings/ai', params } });
  if (role === 'owner') {
    admin.push({ key: 'imports', label: t('nav.imports'), icon: ArrowDownToLine, link: { to: '/w/$workspace/imports', params } });
    admin.push({
      key: 'workspaceSettings',
      label: t('nav.workspaceSettings'),
      icon: Settings,
      link: { to: '/w/$workspace/settings', params, activeOptions: { exact: true } },
    });
  }
  if (isOperator) admin.push({ key: 'operator', label: t('nav.operator'), icon: ShieldCheck, link: { to: '/operator' } });

  // Next to New project too: that is where people look for a way to bring their projects in.
  const importProjects: NavLink | undefined =
    role === 'owner' ? { key: 'importProjects', label: t('nav.importProjects'), icon: ArrowDownToLine, link: { to: '/w/$workspace/imports/new', params } } : undefined;

  const settings: NavLink = { key: 'settings', label: t('nav.settings'), icon: CircleUser, link: { to: '/settings' } };

  return {
    current: workspaces?.find((w) => w.slug === workspace),
    otherWorkspaces: workspaces?.filter((w) => w.slug !== workspace) ?? [],
    projects: projects ?? [],
    pages,
    admin,
    importProjects,
    settings,
  };
}
