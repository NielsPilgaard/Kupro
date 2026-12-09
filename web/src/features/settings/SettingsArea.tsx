import { Link, useParams } from '@tanstack/react-router';
import { useEffect, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Topbar } from '../../app/AppShell';
import { useNav, type NavLink } from '../../app/nav';
import { useUi } from '../../app/UiContext';

/**
 * The Settings area (task 046, prototype 10): one entry in the sidebar, and a menu of its own with the workspace's
 * pages first and the person's after. Each page brings its own `<main>`; on a phone the menu is a strip above it.
 */
export function SettingsArea({ title, actions, children }: { title: string; actions?: ReactNode; children: ReactNode }) {
  const { t } = useTranslation();
  // No issue is on screen here, so an earlier highlight mustn't take the issue shortcuts (P, S, …).
  const { setActiveKey } = useUi();
  useEffect(() => setActiveKey(null), [setActiveKey]);
  return (
    <>
      <Topbar crumbs={[t('settings.title'), title]} actions={actions} />
      <div className="flex min-h-0 flex-1 max-md:flex-col">
        <SettingsMenu />
        {children}
      </div>
    </>
  );
}

function SettingsMenu() {
  const { t } = useTranslation();
  const { workspace } = useParams({ strict: false }) as { workspace: string };
  const nav = useNav(workspace);
  const groups: [string, NavLink[]][] = [
    [nav.current?.name ?? workspace, nav.admin],
    [t('settings.you'), nav.you],
  ];
  const item =
    'flex h-[var(--nav-item)] shrink-0 items-center gap-2 rounded-r1 px-2 whitespace-nowrap hover:bg-sel max-md:h-[var(--control)] max-md:px-2.5';

  return (
    <nav
      aria-label={t('settings.menu')}
      className="flex w-[calc(var(--sidebar)-12px)] shrink-0 flex-col gap-4 overflow-auto border-r border-line px-2 py-4 max-md:w-full max-md:flex-row max-md:gap-3 max-md:border-r-0 max-md:border-b max-md:py-2"
    >
      {groups.map(([heading, links]) => (
        <div key={heading} role="group" aria-label={heading} className="flex flex-col gap-0.5 max-md:flex-row max-md:items-center max-md:gap-1">
          <div className="truncate px-2 pb-1 text-xs font-semibold tracking-wide text-mute uppercase max-md:hidden">{heading}</div>
          {links.map(({ key, label, short, icon: Icon, link }) => (
            <Link key={key} {...link} className={item} activeProps={{ className: 'bg-sel font-semibold', 'aria-current': 'page' }}>
              <Icon size={16} strokeWidth={1.5} aria-hidden="true" className="shrink-0 text-mute" />
              {short ?? label}
            </Link>
          ))}
        </div>
      ))}
    </nav>
  );
}
