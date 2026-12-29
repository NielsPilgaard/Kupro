import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { Link, useNavigate, useRouterState } from '@tanstack/react-router';
import { Ellipsis, LayoutGrid, Layers, LogOut, Plus, Search, X, type LucideIcon } from 'lucide-react';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { listIssuesOptions } from '../api/gen/@tanstack/react-query.gen';
import { signOut } from '../auth/auth';
import { StatusRing } from '../components/ui';
import { projectColorClass } from '../lib/issues';
import { useNav, type NavLink } from './nav';

type Tab = 'myIssues' | 'projects' | 'plan' | 'sprints' | 'more';
type Sheet = 'projects' | 'more';

/** Which tab the current page belongs to; none on the workspace's own index page. */
function tabOf(rest: string): Tab | null {
  if (rest === '' || rest === '/') return null;
  if (rest.startsWith('/my-issues')) return 'myIssues';
  if (rest.startsWith('/plan')) return 'plan';
  if (rest.startsWith('/sprints')) return 'sprints';
  if (rest.startsWith('/p/') || rest.startsWith('/new-project')) return 'projects';
  return 'more';
}

/** The place a page is, as the navigation names it (a nav key, or `p:KEY` for a project); null for anything else. */
function placeOf(rest: string): string | null {
  const project = /^\/p\/([^/]+)/.exec(rest);
  if (project) return `p:${project[1]}`;
  if (rest === '/settings') return 'workspaceSettings';
  const pages: [string, string][] = [
    ['/settings/profile', 'profile'],
    ['/settings/agents', 'agents'],
    ['/settings/voice', 'voice'],
    ['/settings/exports', 'exports'],
    ['/my-issues', 'myIssues'],
    ['/plan', 'plan'],
    ['/sprints', 'sprints'],
    ['/time', 'myTime'],
    ['/team-time', 'teamTime'],
    ['/members', 'members'],
    ['/settings/ai', 'ai'],
    ['/settings/feedback', 'feedback'],
    ['/imports', 'imports'],
  ];
  return pages.find(([path]) => rest.startsWith(path))?.[1] ?? null;
}

/**
 * The phone's navigation (task 042, prototype 04): a bar at the bottom with the places used most one tap away, and
 * Projects and More as sheets above it. More is "Go to": recent places, the rest of the sidebar, and search at the
 * bottom by the thumb. Below `sm` only; the desktop keeps the sidebar.
 */
export function TabBar({ workspace }: { workspace: string }) {
  const { t } = useTranslation();
  const nav = useNav(workspace);
  const pathname = useRouterState({ select: (s) => s.location.pathname });
  // Places visited in this workspace, newest first, for More's Recent. Kept for the session in memory, as the app keeps
  // no state in the browser's storage.
  const [trail, setTrail] = useState<{ at: string; places: string[] }>(() => ({ at: pathname, places: [] }));
  const rest = pathname.startsWith(`/w/${workspace}`) ? pathname.slice(`/w/${workspace}`.length) : null;
  const here = rest === null ? null : placeOf(rest);
  // Settings opens on your profile here: the workspace's pages are listed in the sheet already.
  const settings: NavLink = { ...nav.settings, link: nav.profile.link };
  const places = [...nav.pages, ...nav.admin, ...nav.you, ...(nav.operator ? [nav.operator] : [])];
  if (trail.at !== pathname) setTrail({ at: pathname, places: here ? [here, ...trail.places.filter((p) => p !== here)].slice(0, 6) : trail.places });
  // The sheet belongs to the page it was opened on: moving anywhere closes it.
  const [open, setOpen] = useState<{ sheet: Sheet; at: string } | null>(null);
  const sheet = open?.at === pathname ? open.sheet : null;
  const setSheet = (next: Sheet | null) => {
    setQuery('');
    setOpen(next && { sheet: next, at: pathname });
  };
  const opener = useRef<Record<Sheet, HTMLButtonElement | null>>({ projects: null, more: null });
  const [query, setQuery] = useState('');
  const results = useRef<HTMLDivElement>(null);
  const current = rest === null ? 'more' : tabOf(rest);

  const close = (focusOpener = true) => {
    if (sheet && focusOpener) opener.current[sheet]?.focus();
    setSheet(null);
  };

  const tab = 'relative flex flex-col items-center justify-center gap-0.5 px-1 text-xs whitespace-nowrap text-mute';
  const on = 'font-semibold text-acc-ink before:absolute before:inset-x-[30%] before:top-0 before:h-0.5 before:rounded-b-sm before:bg-acc-ink';
  const page = (key: string, label: string) => {
    const { icon: Icon, link } = nav.pages.find((p) => p.key === key)!;
    return (
      <Link {...link} className={`${tab} ${current === key ? on : ''}`}>
        <Icon size={22} strokeWidth={1.5} aria-hidden="true" />
        {label}
      </Link>
    );
  };
  const toggle = (id: Sheet, label: string, Icon: LucideIcon) => (
    <button
      ref={(el) => {
        opener.current[id] = el;
      }}
      type="button"
      onClick={() => (sheet === id ? close() : setSheet(id))}
      aria-haspopup="dialog"
      aria-expanded={sheet === id}
      aria-current={current === id ? 'page' : undefined}
      className={`${tab} ${current === id ? on : ''}`}
    >
      <Icon size={22} strokeWidth={1.5} aria-hidden="true" />
      {label}
    </button>
  );

  return (
    <>
      {sheet && (
        <NavSheet
          title={t(sheet === 'projects' ? 'nav.projects' : 'nav.more')}
          onClose={close}
          footer={sheet === 'more' && <MoreSearch query={query} onQuery={setQuery} results={results} />}
        >
          {sheet === 'projects' ? (
            <>
              {nav.projects.map((p) => (
                <Link
                  key={p.id}
                  to="/w/$workspace/p/$project"
                  params={{ workspace, project: p.key }}
                  search={{ view: 'list' }}
                  className={item}
                  activeProps={active}
                >
                  <span className={`size-2.5 shrink-0 rounded-[2px] ${projectColorClass[p.color]}`} aria-hidden="true" />
                  <span data-sensitive className="truncate">{p.name}</span>
                  <span className="ml-auto font-mono text-sm text-mute">{p.key}</span>
                </Link>
              ))}
              <Link to="/w/$workspace/new-project" params={{ workspace }} className={item} activeProps={active}>
                <Plus size={18} strokeWidth={1.5} aria-hidden="true" />
                {t('nav.newProject')}
              </Link>
              {nav.importProjects && (
                <Link {...nav.importProjects.link} className={item} activeProps={active}>
                  <nav.importProjects.icon size={18} strokeWidth={1.5} aria-hidden="true" />
                  {nav.importProjects.label}
                </Link>
              )}
            </>
          ) : query.trim() ? (
            <div ref={results}>
              <MoreResults workspace={workspace} query={query} places={[...places, settings]} projects={nav.projects} onDone={() => close(false)} />
            </div>
          ) : (
            <>
              <Recent places={trail.places.filter((p) => p !== here).slice(0, 3)} links={places} nav={nav} workspace={workspace} />
              {nav.pages.filter((p) => !['myIssues', 'plan', 'sprints'].includes(p.key)).map(sheetLink)}
              <Group label={nav.current?.name ?? workspace} />
              {nav.admin.map(sheetLink)}
              {nav.operator && sheetLink(nav.operator)}
              {nav.otherWorkspaces.map((w) => (
                <Link key={w.id} to="/w/$workspace" params={{ workspace: w.slug }} className={item}>
                  <Layers size={18} strokeWidth={1.5} aria-hidden="true" />
                  <span data-sensitive className="truncate">{w.name}</span>
                </Link>
              ))}
              <Group />
              {sheetLink(settings)}
              <button type="button" className={item} onClick={() => void signOut()}>
                <LogOut size={18} strokeWidth={1.5} aria-hidden="true" />
                {t('auth.signOut')}
              </button>
            </>
          )}
        </NavSheet>
      )}
      <nav
        aria-label={t('nav.label')}
        data-tabbar=""
        className="fixed inset-x-0 bottom-0 z-35 grid h-[var(--tabbar)] grid-cols-[repeat(5,auto)] border-t border-line bg-panel pb-[env(safe-area-inset-bottom)] sm:hidden"
      >
        {page('myIssues', t('nav.myIssues'))}
        {toggle('projects', t('nav.projects'), LayoutGrid)}
        {page('plan', t('nav.planShort'))}
        {page('sprints', t('nav.sprints'))}
        {toggle('more', t('nav.more'), Ellipsis)}
      </nav>
    </>
  );
}

const item = 'flex h-11 w-full items-center gap-3 rounded-r1 px-3 text-left text-md hover:bg-sel';
const active = { className: 'bg-sel font-semibold' };

function sheetLink({ key, label, icon: Icon, link }: NavLink) {
  return (
    <Link key={key} {...link} className={item} activeProps={active}>
      <Icon size={18} strokeWidth={1.5} aria-hidden="true" />
      {label}
    </Link>
  );
}

function Group({ label }: { label?: string }) {
  return label ? (
    <div data-sensitive className="truncate px-3 pt-3 pb-1 text-xs font-semibold tracking-wide text-mute uppercase">{label}</div>
  ) : (
    <hr className="mx-3 my-2 border-line" />
  );
}

/** A sheet above the tab bar, which stays visible: a second tap on its tab closes it, as do Escape and the backdrop. */
function NavSheet({ title, onClose, footer, children }: { title: string; onClose(focusOpener?: boolean): void; footer?: React.ReactNode; children: React.ReactNode }) {
  const { t } = useTranslation();
  const ref = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const el = ref.current;
    (el?.querySelector<HTMLElement>('[aria-current="page"]') ?? el?.querySelector<HTMLElement>('a, button:not([data-close])'))?.focus();
  }, []);
  return (
    <>
      <div className="fixed inset-x-0 top-0 bottom-[var(--tabbar)] z-40 bg-scrim sm:hidden" onClick={() => onClose()} aria-hidden="true" />
      <div
        ref={ref}
        role="dialog"
        aria-label={title}
        onKeyDown={(e) => {
          // Escape closes the sheet only, not an issue open behind it.
          if (e.key === 'Escape') {
            e.stopPropagation();
            onClose();
          }
        }}
        className="fixed inset-x-0 bottom-[var(--tabbar)] z-40 flex max-h-[calc(86dvh-var(--tabbar))] flex-col rounded-t-[var(--r2)] border-t border-line bg-panel sm:hidden"
      >
        <div className="flex items-center py-1 pr-1 pl-4">
          <h2 className="flex-1 text-lg font-semibold">{title}</h2>
          <button type="button" data-close="" onClick={() => onClose()} aria-label={t('common.close')} className="grid size-11 place-items-center rounded-r1 hover:bg-sel">
            <X size={18} strokeWidth={1.5} aria-hidden="true" />
          </button>
        </div>
        {/* A link to the page already open changes nothing, so the sheet closes itself. */}
        <div className="overflow-auto px-2 pb-3" onClick={(e) => (e.target as HTMLElement).closest('a') && onClose(false)}>
          {children}
        </div>
        {footer}
      </div>
    </>
  );
}

/** Recently visited places as chips, the newest first: the way back to where you just were. */
function Recent({ places, links, nav, workspace }: { places: string[]; links: NavLink[]; nav: ReturnType<typeof useNav>; workspace: string }) {
  const { t } = useTranslation();
  const chips = places
    .map((place) => {
      if (place.startsWith('p:')) {
        const p = nav.projects.find((x) => x.key === place.slice(2));
        return p && (
          <Link key={place} to="/w/$workspace/p/$project" params={{ workspace, project: p.key }} search={{ view: 'list' }} className={chip}>
            <span className={`size-2.5 shrink-0 rounded-[2px] ${projectColorClass[p.color]}`} aria-hidden="true" />
            <span data-sensitive className="truncate">{p.name}</span>
          </Link>
        );
      }
      const page = links.find((x) => x.key === place);
      return (
        page && (
          <Link key={place} {...page.link} className={chip}>
            <page.icon size={16} strokeWidth={1.5} aria-hidden="true" />
            <span className="truncate">{page.label}</span>
          </Link>
        )
      );
    })
    .filter(Boolean);
  if (chips.length === 0) return null;
  return (
    <>
      <Group label={t('nav.recent')} />
      <div className="flex flex-wrap gap-1.5 px-1 pb-2">{chips}</div>
    </>
  );
}

const chip = 'inline-flex h-9 max-w-full items-center gap-1.5 rounded-full border border-line px-3 hover:bg-sel';

/** Shortest text worth a server search for issues, as in the palette. */
const MIN_SEARCH = 2;

/** What the More search finds: the places whose name or key matches, then issues from the server search. */
function MoreResults({
  workspace,
  query,
  places,
  projects,
  onDone,
}: {
  workspace: string;
  query: string;
  places: NavLink[];
  projects: ReturnType<typeof useNav>['projects'];
  onDone(): void;
}) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const [search, setSearch] = useState('');
  useEffect(() => {
    const id = setTimeout(() => setSearch(query.trim()), 120);
    return () => clearTimeout(id);
  }, [query]);
  const { data: found, isPlaceholderData } = useQuery({
    ...listIssuesOptions({ path: { workspace }, query: { q: search, limit: 8 } }),
    enabled: search.length >= MIN_SEARCH,
    placeholderData: keepPreviousData,
  });
  const q = query.trim().toLowerCase();
  const pages = places.filter((p) => p.label.toLowerCase().includes(q));
  const matching = projects.filter((p) => p.name.toLowerCase().includes(q) || p.key.toLowerCase().includes(q));
  const issues = search.length >= MIN_SEARCH ? (found?.items ?? []) : [];
  // While typing, the issues still show the last search (no flicker), but only issues found for the text in the field
  // can be chosen: Enter must not open an issue that matched what was typed before.
  const stale = isPlaceholderData || search !== query.trim();
  if (pages.length + matching.length + issues.length === 0) return <p className="px-3 py-2 text-mute">{t('nav.noMatches')}</p>;
  return (
    <>
      {matching.map((p) => (
        <Link key={p.id} to="/w/$workspace/p/$project" params={{ workspace, project: p.key }} search={{ view: 'list' }} className={item}>
          <span className={`size-2.5 shrink-0 rounded-[2px] ${projectColorClass[p.color]}`} aria-hidden="true" />
          <span data-sensitive className="truncate">{p.name}</span>
          <span className="ml-auto font-mono text-sm text-mute">{p.key}</span>
        </Link>
      ))}
      {pages.map(sheetLink)}
      {issues.map((i) => (
        <button
          key={i.key}
          type="button"
          disabled={stale}
          className={`${item} disabled:opacity-60`}
          onClick={() => {
            onDone();
            void navigate({ to: '.', search: (prev: Record<string, unknown>) => ({ ...prev, issue: i.key }) });
          }}
        >
          <StatusRing state={i.state} />
          <span data-sensitive className="min-w-0 flex-1 truncate">{i.title}</span>
          <span className="font-mono text-sm text-mute">{i.key}</span>
        </button>
      ))}
    </>
  );
}

/**
 * The search field at the bottom of More, by the thumb. Enter takes the first result. It is not focused when More
 * opens: that would raise the phone keyboard over half the sheet.
 */
function MoreSearch({ query, onQuery, results }: { query: string; onQuery(q: string): void; results: React.RefObject<HTMLDivElement | null> }) {
  const { t } = useTranslation();
  return (
    <form
      className="mx-2 mb-3 flex items-center gap-2 rounded-r2 border border-line bg-bg px-3 focus-within:border-acc"
      onSubmit={(e) => {
        e.preventDefault();
        results.current?.querySelector<HTMLElement>('a, button:enabled')?.click();
      }}
    >
      <Search size={18} strokeWidth={1.5} className="shrink-0 text-mute" aria-hidden="true" />
      <input
        type="search"
        value={query}
        onChange={(e) => onQuery(e.target.value)}
        placeholder={t('nav.searchPlaceholder')}
        aria-label={t('nav.searchPlaceholder')}
        className="h-11 min-w-0 flex-1 bg-transparent text-lg outline-none"
      />
    </form>
  );
}
