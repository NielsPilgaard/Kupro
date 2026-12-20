import { useQuery } from '@tanstack/react-query';
import type { LinkProps } from '@tanstack/react-router';
import {
  ArrowDownToLine,
  AudioLines,
  CalendarRange,
  CircleUser,
  Clock,
  Inbox,
  IterationCw,
  KeyRound,
  MessageSquareText,
  Mic,
  PackageOpen,
  Settings,
  SlidersHorizontal,
  ShieldCheck,
  Users,
  UsersRound,
  type LucideIcon,
} from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { getWorkspaceOptions, listProjectsOptions, listWorkspacesOptions } from '../api/gen/@tanstack/react-query.gen';
import { useIsOperator } from '../auth/roles';

export type NavLink = {
  key: string;
  label: string;
  /** Shorter name inside the Settings menu, where the group heading gives the context. */
  short?: string;
  icon: LucideIcon;
  link: LinkProps;
};

/**
 * Every place the workspace navigation links to, for the desktop sidebar, the phone tab bar and the Settings menu
 * alike (tasks 042, 046), so they never disagree about what a role can reach.
 */
export function useNav(workspace: string) {
  const { t } = useTranslation();
  const { data: workspaces } = useQuery(listWorkspacesOptions());
  const { data: projects } = useQuery(listProjectsOptions({ path: { workspace } }));
  const { data: info } = useQuery(getWorkspaceOptions({ path: { workspace } }));
  const isOperator = useIsOperator();
  const params = { workspace };
  const role = info?.role;
  const owner = role === 'owner';
  const time = !!info?.timeRegistration;

  const pages: NavLink[] = [
    {
      key: 'myIssues',
      label: t('nav.myIssues'),
      icon: Inbox,
      link: { to: '/w/$workspace/my-issues', params },
    },
    {
      key: 'plan',
      label: t('nav.plan'),
      icon: CalendarRange,
      link: { to: '/w/$workspace/plan', params },
    },
    {
      key: 'sprints',
      label: t('nav.sprints'),
      icon: IterationCw,
      link: { to: '/w/$workspace/sprints', params },
    },
  ];
  if (time && role !== 'guest')
    pages.push({
      key: 'myTime',
      label: t('nav.myTime'),
      icon: Clock,
      link: { to: '/w/$workspace/time', params },
    });
  if (time && owner)
    pages.push({
      key: 'teamTime',
      label: t('nav.teamTime'),
      icon: UsersRound,
      link: { to: '/w/$workspace/team-time', params },
    });

  // Settings, the workspace's half: what the role may see (prototype 10).
  const general: NavLink = {
    key: 'workspaceSettings',
    label: t('nav.workspaceSettings'),
    short: t('nav.general'),
    icon: SlidersHorizontal,
    link: {
      to: '/w/$workspace/settings',
      params,
      activeOptions: { exact: true },
    },
  };
  const admin: NavLink[] = owner ? [general] : [];
  admin.push({
    key: 'members',
    label: t('nav.members'),
    icon: Users,
    link: { to: '/w/$workspace/members', params },
  });
  if (info && role !== 'guest')
    admin.push({
      key: 'ai',
      label: t('nav.ai'),
      icon: AudioLines,
      link: { to: '/w/$workspace/settings/ai', params },
    });
  if (owner)
    admin.push({
      key: 'imports',
      label: t('nav.imports'),
      icon: ArrowDownToLine,
      link: { to: '/w/$workspace/imports', params },
    });
  if (owner)
    admin.push({
      key: 'feedback',
      label: t('nav.feedback'),
      icon: MessageSquareText,
      link: { to: '/w/$workspace/settings/feedback', params },
    });

  // Settings, the person's half: the same in every workspace.
  const profile: NavLink = {
    key: 'profile',
    label: t('nav.profile'),
    icon: CircleUser,
    link: { to: '/w/$workspace/settings/profile', params },
  };
  const you: NavLink[] = [
    profile,
    {
      key: 'agents',
      label: t('nav.agents'),
      icon: KeyRound,
      link: { to: '/w/$workspace/settings/agents', params },
    },
    {
      key: 'voice',
      label: t('nav.voice'),
      icon: Mic,
      link: { to: '/w/$workspace/settings/voice', params },
    },
  ];
  if (workspaces?.some((w) => w.role === 'owner'))
    you.push({
      key: 'exports',
      label: t('nav.exports'),
      icon: PackageOpen,
      link: { to: '/w/$workspace/settings/exports', params },
    });

  const operator: NavLink | undefined = isOperator
    ? {
        key: 'operator',
        label: t('nav.operator'),
        icon: ShieldCheck,
        link: { to: '/operator' },
      }
    : undefined;

  // Next to New project too: that is where people look for a way to bring their projects in.
  const importProjects: NavLink | undefined = owner
    ? {
        key: 'importProjects',
        label: t('nav.importProjects'),
        icon: ArrowDownToLine,
        link: { to: '/w/$workspace/imports/new', params },
      }
    : undefined;

  // The one way into Settings: owners land on General, everyone else on Members.
  const settings: NavLink = {
    key: 'settings',
    label: t('nav.settings'),
    icon: Settings,
    link: owner ? general.link : { to: '/w/$workspace/members', params },
  };

  return {
    current: workspaces?.find((w) => w.slug === workspace),
    otherWorkspaces: workspaces?.filter((w) => w.slug !== workspace) ?? [],
    projects: projects ?? [],
    pages,
    admin,
    you,
    profile,
    operator,
    importProjects,
    settings,
  };
}

/** Paths below `/w/:workspace` that belong to the Settings area: the sidebar's Settings link is lit on all of them. */
export function inSettings(rest: string) {
  return ['/members', '/imports', '/settings'].some((p) => rest === p || rest.startsWith(`${p}/`));
}
