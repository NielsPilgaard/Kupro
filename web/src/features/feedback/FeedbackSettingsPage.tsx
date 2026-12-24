import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Navigate, useParams } from '@tanstack/react-router';
import { Check, ChevronLeft, Link2, Mail, MailX, MessageSquareText, Plus, X } from 'lucide-react';
import { useId, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import {
  createFeedbackKeyMutation,
  createProjectMutation,
  getMeOptions,
  getWorkspaceOptions,
  listFeedbackKeysOptions,
  listFeedbackKeysQueryKey,
  listProjectsOptions,
  listProjectsQueryKey,
  revokeFeedbackKeyMutation,
  updateFeedbackKeyMutation,
} from '../../api/gen/@tanstack/react-query.gen';
import type { FeedbackAppearance, FeedbackKeyResponse, FeedbackPosition, UpdateFeedbackKeyRequest } from '../../api/gen/types.gen';
import { CopyText } from '../../components/CopyText';
import { useToast } from '../../components/Toasts';
import { Button, LabelPill } from '../../components/ui';
import { freeKeyOf, useDate, useDateTime } from '../../lib/format';
import { problemCode } from '../ai/ai';
import { SettingsArea } from '../settings/SettingsArea';
import { darkTextOn, errorText, guideLink, siteOf } from './feedbackKeys';
import { InstallSteps } from './InstallSteps';
import { NotificationsTab } from './NotificationsTab';

const field = 'h-[var(--control)] rounded-r1 border border-line bg-panel px-2.5';
const labelled = 'flex flex-col gap-1 text-sm';
const box = 'rounded-r2 border border-line bg-panel p-4';
/** While a site isn't seen yet, the list is asked again this often, so "Waiting" turns green by itself. */
const waitingPoll = 10_000;
/** The project picker's last option: make a project for the site's reports. */
const newProject = '+new';

/**
 * `/w/:workspace/settings/feedback` (task 047 §4, prototype 07, the owner's pick): one card per site, each a small
 * picture of the site with its button. A site opens on Install (one line, steps per platform, a link for whoever edits
 * the site, a live check), Button, Notifications (task 079) and Access. A site is a publishable key. Owners only, as the
 * endpoints are. Parity: `kupro feedback keys` and `kupro feedback notifications`.
 */
export function FeedbackSettingsPage() {
  const { t } = useTranslation();
  const { workspace } = useParams({ strict: false }) as { workspace: string };
  const path = { workspace };
  const { data: info } = useQuery(getWorkspaceOptions({ path }));
  const owner = info?.role === 'owner';
  const [openId, setOpenId] = useState<string | null>(null);
  const keys = useQuery({
    ...listFeedbackKeysOptions({ path }),
    enabled: owner,
    refetchInterval: (query) => (query.state.data?.some((k) => k.id === openId && !k.lastSeenAt && !k.revokedAt) ? waitingPoll : false),
  });

  // The menu hides the page from others, so an old link goes to the profile.
  if (info && !owner) return <Navigate to="/w/$workspace/settings/profile" params={{ workspace }} replace />;
  const open = keys.data?.find((k) => k.id === openId && !k.revokedAt);

  return (
    <SettingsArea title={t('feedback.title')}>
      <main className="mx-auto flex w-full max-w-5xl min-w-0 flex-col gap-6 overflow-auto p-6 max-sm:p-4">
        {open ? (
          <SiteDetail workspace={workspace} item={open} onBack={() => setOpenId(null)} />
        ) : (
          <>
            <section className="flex flex-col gap-1.5">
              <h2 className="font-display text-xl font-semibold">{t('feedback.heading')}</h2>
              <p className="max-w-[62ch] text-md">{t('feedback.lede')}</p>
            </section>
            {keys.isError && (
              <p role="alert" className="text-bad">
                {t('feedback.loadFailed')}
              </p>
            )}
            {keys.isPending && owner && <p className="text-mute">{t('common.loading')}</p>}
            {keys.data && (
              <section aria-label={t('feedback.sites')} className="grid grid-cols-[repeat(auto-fill,minmax(16rem,1fr))] gap-3.5">
                {keys.data.map((k) => (
                  <SiteCard key={k.id} item={k} onOpen={() => setOpenId(k.id)} />
                ))}
                <AddSite workspace={workspace} onAdded={(k) => setOpenId(k.id)} />
              </section>
            )}
          </>
        )}
      </main>
    </SettingsArea>
  );
}

function useRefreshKeys(workspace: string) {
  const qc = useQueryClient();
  return () => qc.invalidateQueries({ queryKey: listFeedbackKeysQueryKey({ path: { workspace } }) });
}

/** "Live", "Not seen yet" or "Stopped", with a dot in the matching colour. */
function Status({ item }: { item: FeedbackKeyResponse }) {
  const { t } = useTranslation();
  const date = useDate();
  const dateTime = useDateTime();
  const site = siteOf(item.origins, item.name);
  const [dot, text] = item.revokedAt
    ? ['bg-bad', t('feedback.status.stopped', { date: date(item.revokedAt) })]
    : item.lastSeenAt
      ? ['bg-ok', t('feedback.status.live', { date: dateTime(item.lastSeenAt) })]
      : ['bg-warn', t('feedback.status.waiting', { site })];
  return (
    <span className="inline-flex items-center gap-2 text-sm" data-testid="feedback-status">
      <span aria-hidden="true" className={`size-2 shrink-0 rounded-full ${dot}`} />
      {/* Only "waiting" names the site. */}
      <span data-sensitive={!item.revokedAt && !item.lastSeenAt ? true : undefined}>{text}</span>
    </span>
  );
}

function SiteCard({ item, onOpen }: { item: FeedbackKeyResponse; onOpen: () => void }) {
  const { t } = useTranslation();
  const date = useDate();
  const body = (
    <>
      <SitePreview site={siteOf(item.origins, item.name)} look={item.appearance} />
      <span className="flex flex-col gap-1 px-1 pb-1">
        <span data-sensitive className="font-semibold">{item.name}</span>
        <Status item={item} />
        <span className="text-xs text-mute">
          {item.lastUsedAt ? t('feedback.lastReport', { date: date(item.lastUsedAt) }) : t('feedback.noReports')} ·{' '}
          {t('feedback.toProject', { project: item.project })}
        </span>
        {!item.revokedAt && <NotifyPill item={item} />}
      </span>
    </>
  );
  const card = 'flex flex-col gap-2.5 rounded-r2 border border-line bg-panel p-2.5 text-left';
  return item.revokedAt ? (
    <div className={`${card} opacity-60`} data-testid="feedback-site">
      {body}
    </div>
  ) : (
    <button type="button" onClick={onOpen} className={`${card} hover:border-acc`} data-testid="feedback-site">
      {body}
    </button>
  );
}

/** Who hears about the site's reports: "Emails 2 addresses · 1 waiting", "Emails no one" or "No emails". */
function NotifyPill({ item }: { item: FeedbackKeyResponse }) {
  const { t } = useTranslation();
  const off = item.notify === 'off';
  const text = off
    ? t('feedback.notify.pill.off')
    : item.notified || item.notifyWaiting
      ? [
          t('feedback.notify.pill.emails', { count: item.notified }),
          item.notifyWaiting ? t('feedback.notify.pill.waiting', { count: item.notifyWaiting }) : '',
        ]
          .filter(Boolean)
          .join(' · ') + (item.notify === 'daily' ? t('feedback.notify.pill.daily') : '')
      : t('feedback.notify.pill.noOne');
  const Icon = off ? MailX : Mail;
  return (
    <span className="inline-flex w-fit items-center gap-1.5 rounded-full border border-line px-2 py-0.5 text-xs text-mute" data-testid="notify-pill">
      <Icon size={12} strokeWidth={1.5} aria-hidden="true" />
      {text}
    </span>
  );
}

/** A small browser window: the site with the button where it will sit, as the widget draws it. */
function SitePreview({ site, look, big = false }: { site: string; look: FeedbackAppearance; big?: boolean }) {
  const { t } = useTranslation();
  const colour = look.accent ? `${darkTextOn(look.accent) ? 'text-side' : 'text-side-ink'}` : 'bg-ink text-bg';
  return (
    <div
      role="img"
      aria-label={t('feedback.previewOf', { site })}
      className={`pointer-events-none relative overflow-hidden rounded-r2 border border-line bg-panel ${big ? 'min-h-72' : 'min-h-32'}`}
    >
      <div className="flex h-7 items-center gap-1.5 border-b border-line bg-sunk px-2 font-mono text-xs text-mute">
        {[0, 1, 2].map((i) => (
          <span key={i} className="size-2 rounded-full bg-line" />
        ))}
        <span className="ml-1 min-w-0 flex-1 truncate rounded-[4px] bg-panel px-2 leading-5" data-sensitive>{site}</span>
      </div>
      <div className="flex flex-col gap-2 p-4" aria-hidden="true">
        <span className="h-3 w-2/5 rounded-[3px] bg-line" />
        <span className="h-2 rounded-[3px] bg-line" />
        <span className="h-2 w-4/5 rounded-[3px] bg-line" />
        <span className={`rounded-r1 bg-sunk ${big ? 'h-28' : 'h-10'}`} />
      </div>
      {look.trigger === 'floating' ? (
        <span
          className={`absolute bottom-3 inline-flex h-8 items-center gap-1.5 rounded-full px-3 text-sm font-semibold whitespace-nowrap shadow-[var(--shadow-float)] ${look.position === 'bottomLeft' ? 'left-3' : 'right-3'} ${colour}`}
          style={look.accent ? { background: look.accent } : undefined}
        >
          <MessageSquareText size={14} strokeWidth={1.75} aria-hidden="true" />
          {look.buttonText || t('feedback.buttonTextDefault')}
        </span>
      ) : (
        <span className="absolute right-3 bottom-3 rounded-r1 border border-dashed border-line bg-panel px-2 py-1 text-xs text-mute">
          {t('feedback.ownButton')}
        </span>
      )}
    </div>
  );
}

/**
 * The dashed card that turns into the two questions a new site needs: its address and its project. The project can be
 * a new one, made first; a workspace without projects starts there.
 */
function AddSite({ workspace, onAdded }: { workspace: string; onAdded: (key: FeedbackKeyResponse) => void }) {
  const { t } = useTranslation();
  const id = useId();
  const qc = useQueryClient();
  const refresh = useRefreshKeys(workspace);
  const { data: projects } = useQuery(listProjectsOptions({ path: { workspace } }));
  const { data: me } = useQuery(getMeOptions());
  const [adding, setAdding] = useState(false);
  const [address, setAddress] = useState('');
  const [project, setProject] = useState('');
  const [projectName, setProjectName] = useState('');
  const chosen = project || projects?.[0]?.key || (projects ? newProject : '');
  const making = chosen === newProject;
  // As on the New project page, the key comes from the name and skips the workspace's keys.
  const newKey = freeKeyOf(projectName, projects?.map((p) => p.key) ?? []);
  const makeProject = useMutation({
    ...createProjectMutation(),
    onSuccess: (p) => {
      setProject(p.key);
      setProjectName('');
      void qc.invalidateQueries({ queryKey: listProjectsQueryKey({ path: { workspace } }) });
    },
  });
  const create = useMutation({
    ...createFeedbackKeyMutation(),
    onSuccess: (key) => {
      setAdding(false);
      setAddress('');
      void refresh();
      onAdded(key);
    },
  });
  // The API reads the address, scheme included (http://localhost:5173); the name is the same without it, at most 100.
  const origin = address.trim().replace(/\/+$/, '');
  const site = origin.replace(/^https?:\/\//, '');
  const ready = site && (making ? newKey.length >= 2 && projectName.trim() : chosen);
  const submit = async () => {
    // A project made on an earlier try that the key then refused stays chosen, so a retry doesn't make it twice.
    const key = making ? (await makeProject.mutateAsync({ path: { workspace }, body: { key: newKey, name: projectName.trim() } })).key : chosen;
    create.mutate({ path: { workspace }, body: { name: site.slice(0, 100), project: key, origins: [origin] } });
  };

  if (!adding)
    return (
      <button
        type="button"
        onClick={() => setAdding(true)}
        className="flex min-h-56 flex-col items-center justify-center gap-1.5 rounded-r2 border border-dashed border-line p-4 text-center text-mute hover:border-acc hover:text-ink"
        data-testid="feedback-add"
      >
        <Plus size={18} strokeWidth={1.5} aria-hidden="true" />
        <span className="font-semibold">{t('feedback.add')}</span>
        <span className="text-xs">{t('feedback.addHint')}</span>
      </button>
    );
  return (
    <form
      aria-label={t('feedback.add')}
      className="flex flex-col gap-3 rounded-r2 border border-dashed border-line bg-panel p-4"
      onSubmit={(e) => {
        e.preventDefault();
        if (ready) submit().catch(() => {}); // the alerts below show what failed
      }}
    >
      <span className="font-semibold">{t('feedback.add')}</span>
      <label className={labelled} htmlFor={`${id}-address`}>
        {t('feedback.address')}
      </label>
      <input
        id={`${id}-address`}
        autoFocus
        value={address}
        onChange={(e) => setAddress(e.target.value)}
        placeholder="example.com"
        maxLength={200}
        className={`${field} -mt-2`}
      />
      <label className={labelled}>
        {t('feedback.reportsTo')}
        <select
          value={chosen}
          onChange={(e) => {
            setProject(e.target.value);
            makeProject.reset();
          }}
          className={field}
        >
          {projects?.map((p) => (
            <option key={p.key} value={p.key}>
              {p.key} · {p.name}
            </option>
          ))}
          <option value={newProject}>{t('feedback.newProject')}</option>
        </select>
      </label>
      {making && (
        <div className={labelled}>
          <label htmlFor={`${id}-project`}>{t('project.name')}</label>
          <input
            id={`${id}-project`}
            value={projectName}
            onChange={(e) => {
              setProjectName(e.target.value);
              makeProject.reset();
            }}
            maxLength={100}
            className={field}
          />
          <span className="text-xs text-mute" data-sensitive={newKey.length >= 2 || undefined}>
            {newKey.length >= 2 ? t('project.keyHint', { key: newKey }) : t('project.nameHint')}
          </span>
        </div>
      )}
      {me && (
        <p className="flex items-start gap-1.5 text-xs text-mute">
          <Mail size={14} strokeWidth={1.5} aria-hidden="true" className="mt-px shrink-0" />
          <span data-sensitive>{t('feedback.notify.addSiteNote', { me: me.email })}</span>
        </p>
      )}
      {makeProject.isError && (
        <p role="alert" className="text-sm text-bad">
          {problemCode(makeProject.error) === 'project_key_taken' ? t('project.keyTaken', { key: newKey }) : errorText(t, makeProject.error)}
        </p>
      )}
      {create.isError && (
        <p role="alert" className="text-sm text-bad">
          {errorText(t, create.error)}
        </p>
      )}
      <div className="flex gap-2">
        <Button variant="primary" type="submit" disabled={!ready || makeProject.isPending || create.isPending}>
          {t('feedback.create')}
        </Button>
        <Button variant="ghost" onClick={() => setAdding(false)}>
          {t('common.cancel')}
        </Button>
      </div>
    </form>
  );
}

type Tab = 'install' | 'button' | 'notifications' | 'access';

function SiteDetail({ workspace, item, onBack }: { workspace: string; item: FeedbackKeyResponse; onBack: () => void }) {
  const { t } = useTranslation();
  const id = useId();
  // A site that is live is mostly opened to change its button; a new one to put it on.
  const [tab, setTab] = useState<Tab>(item.lastSeenAt ? 'button' : 'install');
  const site = siteOf(item.origins, item.name);
  const tabs: Tab[] = ['install', 'button', 'notifications', 'access'];

  return (
    <>
      <button type="button" onClick={onBack} className="inline-flex w-fit items-center gap-1 text-sm text-acc-ink hover:underline">
        <ChevronLeft size={16} strokeWidth={1.5} aria-hidden="true" />
        {t('feedback.back')}
      </button>
      <section className="flex flex-col gap-1.5">
        <h2 id={`site-${item.id}`} data-sensitive className="font-display text-xl font-semibold">{item.name}</h2>
        <Status item={item} />
      </section>
      <div role="tablist" aria-labelledby={`site-${item.id}`} className="flex gap-1 overflow-x-auto border-b border-line">
        {tabs.map((k) => (
          <button
            key={k}
            type="button"
            role="tab"
            id={`${id}-${k}`}
            aria-selected={tab === k}
            aria-controls={`${id}-panel`}
            onClick={() => setTab(k)}
            className="-mb-px shrink-0 border-b-2 border-transparent px-3 py-2 text-mute aria-selected:border-acc aria-selected:font-semibold aria-selected:text-ink"
          >
            {t(`feedback.tabs.${k}`)}
          </button>
        ))}
      </div>
      <div role="tabpanel" id={`${id}-panel`} aria-labelledby={`${id}-${tab}`}>
        {tab === 'install' && (
          <div className={`${box} flex flex-col gap-4`}>
            <InstallSteps keyValue={item.key} site={site} />
            <HandOff link={guideLink(window.location.origin, item.key, site)} />
            <LiveCheck item={item} site={site} />
          </div>
        )}
        {tab === 'button' && <ButtonTab key={item.id} workspace={workspace} item={item} site={site} />}
        {tab === 'notifications' && <NotificationsTab workspace={workspace} item={item} site={site} />}
        {tab === 'access' && <AccessTab workspace={workspace} item={item} site={site} />}
      </div>
    </>
  );
}

function HandOff({ link }: { link: string }) {
  const { t } = useTranslation();
  const [copied, setCopied] = useState(false);
  return (
    <div className="flex flex-wrap items-center gap-3 rounded-r2 bg-sunk px-3 py-2.5 text-sm">
      <span className="min-w-48 flex-1">{t('feedback.handoff')}</span>
      <Button
        onClick={() =>
          void navigator.clipboard.writeText(link).then(() => {
            setCopied(true);
            setTimeout(() => setCopied(false), 1500);
          })
        }
        data-testid="feedback-handoff"
      >
        {copied ? <Check size={16} strokeWidth={2} aria-hidden="true" /> : <Link2 size={16} strokeWidth={1.5} aria-hidden="true" />}
        {copied ? t('settings.copied') : t('feedback.copyLink')}
      </Button>
    </div>
  );
}

function LiveCheck({ item, site }: { item: FeedbackKeyResponse; site: string }) {
  const { t } = useTranslation();
  return item.lastSeenAt ? (
    <div
      role="status"
      className="flex items-center gap-2.5 rounded-r2 border border-ok bg-[color-mix(in_srgb,var(--ok)_9%,var(--panel))] px-3.5 py-3 text-sm"
      data-testid="feedback-live"
    >
      <Check size={16} strokeWidth={2} aria-hidden="true" className="shrink-0 text-ok" />
      <span>
        <b data-sensitive>{t('feedback.live', { site })}</b> {t('feedback.liveHint')}
      </span>
    </div>
  ) : (
    <div role="status" className="flex items-center gap-2.5 rounded-r2 border border-dashed border-line px-3.5 py-3 text-sm" data-testid="feedback-waiting">
      <span aria-hidden="true" className="size-4 shrink-0 animate-spin rounded-full border-2 border-line border-t-warn motion-reduce:animate-none" />
      <span>
        <b data-sensitive>{t('feedback.waiting', { site })}</b> {t('feedback.waitingHint')}
      </span>
    </div>
  );
}

/** Colours to pick from, read from the design tokens when picked: the key stores `#rrggbb`. Null is the widget's own. */
const swatches = ['acc', 'proj-fjord', 'proj-copper', 'proj-plum', 'proj-brick'] as const;
const tokenColour = (name: string) => getComputedStyle(document.documentElement).getPropertyValue(`--${name}`).trim().toLowerCase();

/** The button: floating or the host's own, which corner, its text and colour, with the site's picture following along. */
function ButtonTab({ workspace, item, site }: { workspace: string; item: FeedbackKeyResponse; site: string }) {
  const { t } = useTranslation();
  const id = useId();
  const refresh = useRefreshKeys(workspace);
  const saved = item.appearance;
  const [look, setLook] = useState<FeedbackAppearance>(saved);
  const set = (change: Partial<FeedbackAppearance>) => setLook((l) => ({ ...l, ...change }));
  const update = useMutation({ ...updateFeedbackKeyMutation(), onSuccess: refresh });
  // Only what changed is sent; an empty text or colour goes back to the widget's own.
  const body: UpdateFeedbackKeyRequest = {};
  if (look.trigger !== saved.trigger) body.trigger = look.trigger;
  if (look.position !== saved.position) body.position = look.position;
  if ((look.buttonText ?? '').trim() !== (saved.buttonText ?? '')) body.buttonText = (look.buttonText ?? '').trim();
  if ((look.accent ?? '') !== (saved.accent ?? '')) body.accent = look.accent ?? '';
  const changed = Object.keys(body).length > 0;
  const floating = look.trigger === 'floating';
  const accent = look.accent?.toLowerCase() ?? null;
  const ring = 'size-7 rounded-full border border-line aria-pressed:outline-2 aria-pressed:outline-offset-2 aria-pressed:outline-ink';

  return (
    <form
      aria-label={t('feedback.tabs.button')}
      className={`${box} grid grid-cols-[minmax(0,1fr)_minmax(0,1.2fr)] gap-5 max-md:grid-cols-1`}
      onSubmit={(e) => {
        e.preventDefault();
        if (changed) update.mutate({ path: { workspace, id: item.id }, body });
      }}
    >
      <div className="flex flex-col gap-4">
        <div className="flex flex-col gap-1">
          <div className="flex items-center gap-3">
            <span id={`${id}-floating`} className="flex-1 font-semibold">
              {t('feedback.floating')}
            </span>
            <Switch on={floating} onChange={(on) => set({ trigger: on ? 'floating' : 'none' })} labelledBy={`${id}-floating`} />
          </div>
          <span className="text-sm text-mute">{t(floating ? 'feedback.floatingOn' : 'feedback.floatingOff')}</span>
        </div>
        {floating && (
          <>
            <div className={labelled} role="group" aria-labelledby={`${id}-position`}>
              <span id={`${id}-position`} className="font-semibold">
                {t('feedback.position')}
              </span>
              <div className="inline-flex w-fit rounded-r1 bg-sunk p-0.5">
                {(['bottomLeft', 'bottomRight'] as FeedbackPosition[]).map((p) => (
                  <button
                    key={p}
                    type="button"
                    aria-pressed={look.position === p}
                    onClick={() => set({ position: p })}
                    className="h-[calc(var(--control)-4px)] rounded-r1 px-3 text-sm text-mute aria-pressed:bg-panel aria-pressed:font-semibold aria-pressed:text-ink"
                  >
                    {t(`feedback.positions.${p}`)}
                  </button>
                ))}
              </div>
            </div>
            <label className={labelled}>
              <span className="font-semibold">{t('feedback.buttonText')}</span>
              <input
                value={look.buttonText ?? ''}
                onChange={(e) => set({ buttonText: e.target.value })}
                placeholder={t('feedback.buttonTextDefault')}
                maxLength={40}
                className={`${field} max-w-72`}
              />
            </label>
            <div className={labelled} role="group" aria-labelledby={`${id}-colour`}>
              <span id={`${id}-colour`} className="font-semibold">
                {t('feedback.colour')}
              </span>
              <div className="flex flex-wrap items-center gap-2">
                <button
                  type="button"
                  aria-pressed={accent === null}
                  aria-label={t('feedback.colours.own')}
                  title={t('feedback.colours.own')}
                  onClick={() => set({ accent: null })}
                  className={`${ring} bg-ink`}
                />
                {swatches.map((s) => (
                  <button
                    key={s}
                    type="button"
                    aria-pressed={accent !== null && accent === tokenColour(s)}
                    aria-label={t(`feedback.colours.${s}`)}
                    title={t(`feedback.colours.${s}`)}
                    onClick={() => set({ accent: tokenColour(s) })}
                    className={ring}
                    style={{ background: `var(--${s})` }}
                  />
                ))}
                <input
                  type="color"
                  value={accent ?? tokenColour('acc')}
                  onChange={(e) => set({ accent: e.target.value })}
                  aria-label={t('feedback.colours.custom')}
                  title={t('feedback.colours.custom')}
                  className="h-7 w-10 cursor-pointer rounded-r1 border border-line bg-panel p-0.5"
                />
              </div>
            </div>
          </>
        )}
        {update.isError && (
          <p role="alert" className="text-sm text-bad">
            {errorText(t, update.error)}
          </p>
        )}
        <div className="flex items-center gap-2">
          <Button variant="primary" type="submit" disabled={!changed || update.isPending}>
            {t('common.save')}
          </Button>
          {changed && (
            <Button variant="ghost" onClick={() => setLook(saved)}>
              {t('feedback.undo')}
            </Button>
          )}
          <span className="text-sm text-mute">{t('feedback.appearanceHint')}</span>
        </div>
      </div>
      <div className="max-md:order-first">
        <SitePreview site={site} look={look} big />
      </div>
    </form>
  );
}

function Switch({ on, onChange, labelledBy }: { on: boolean; onChange: (on: boolean) => void; labelledBy: string }) {
  return (
    <button
      type="button"
      role="switch"
      aria-checked={on}
      aria-labelledby={labelledBy}
      onClick={() => onChange(!on)}
      className="relative h-[22px] w-[38px] shrink-0 rounded-full bg-line transition-colors duration-[var(--dur-1)] aria-checked:bg-acc"
    >
      <span
        aria-hidden="true"
        className={`absolute top-[3px] size-4 rounded-full bg-panel transition-[left] duration-[var(--dur-1)] ${on ? 'left-[19px]' : 'left-[3px]'}`}
      />
    </button>
  );
}

/** Where reports go, which sites may send them, and the developer's corner: the key, the CLI, stopping the button. */
function AccessTab({ workspace, item, site }: { workspace: string; item: FeedbackKeyResponse; site: string }) {
  const { t } = useTranslation();
  const toast = useToast();
  const refresh = useRefreshKeys(workspace);
  const { data: projects } = useQuery(listProjectsOptions({ path: { workspace } }));
  const [adding, setAdding] = useState(false);
  const [address, setAddress] = useState('');
  const update = useMutation({
    ...updateFeedbackKeyMutation(),
    onSuccess: () => {
      setAdding(false);
      setAddress('');
      // Pending until the list is fresh: the next change sends the whole list of sites, made from this one.
      return refresh();
    },
  });
  const emailsId = useId();
  const switchEmails = useMutation({
    ...updateFeedbackKeyMutation(),
    onSuccess: refresh,
    onError: (error) => toast.error(errorText(t, error)),
  });
  const revoke = useMutation({
    ...revokeFeedbackKeyMutation(),
    onError: (error) => toast.error(errorText(t, error)),
    onSettled: refresh,
  });
  const saveOrigins = (origins: string[]) => update.mutate({ path: { workspace, id: item.id }, body: { origins } });
  const project = projects?.find((p) => p.key === item.project);

  return (
    <div className={`${box} flex flex-col gap-5`}>
      <Question label={t('feedback.reportsTo')} hint={t('feedback.reportsToHint')}>
        <span>
          <span className="font-mono">{item.project}</span>
          {project && <span data-sensitive> · {project.name}</span>} <LabelPill name="feedback" />
        </span>
      </Question>
      <Question label={t('feedback.onlyFrom')} hint={t('feedback.onlyFromHint')}>
        <div className="flex flex-wrap items-center gap-2">
          {item.origins.map((o) => {
            const host = o.replace(/^https:\/\//, '');
            return (
              <span key={o} data-sensitive className="inline-flex h-8 items-center gap-1 rounded-full border border-line pr-1 pl-3 font-mono text-sm">
                {host}
                <button
                  type="button"
                  aria-label={t('feedback.removeSite', { site: host })}
                  disabled={item.origins.length < 2 || update.isPending}
                  onClick={() => saveOrigins(item.origins.filter((x) => x !== o))}
                  className="inline-flex size-6 items-center justify-center rounded-full text-mute hover:bg-sel hover:text-ink disabled:opacity-40"
                >
                  <X size={14} strokeWidth={1.5} aria-hidden="true" />
                </button>
              </span>
            );
          })}
          {adding ? (
            <form
              className="flex gap-2"
              onSubmit={(e) => {
                e.preventDefault();
                if (address.trim()) saveOrigins([...item.origins, address.trim()]);
              }}
            >
              <input
                autoFocus
                value={address}
                onChange={(e) => setAddress(e.target.value)}
                aria-label={t('feedback.address')}
                placeholder="app.example.com"
                className={`${field} w-56`}
              />
              <Button type="submit" disabled={!address.trim() || update.isPending}>
                {t('feedback.create')}
              </Button>
            </form>
          ) : (
            <Button variant="ghost" onClick={() => setAdding(true)}>
              <Plus size={16} strokeWidth={1.5} aria-hidden="true" />
              {t('feedback.create')}
            </Button>
          )}
        </div>
        {update.isError && (
          <p role="alert" className="text-sm text-bad">
            {errorText(t, update.error)}
          </p>
        )}
      </Question>
      <div className="flex flex-col gap-1">
        <div className="flex items-center gap-3">
          <span id={emailsId} className="flex-1 font-semibold">
            {t('feedback.statusEmails')}
          </span>
          <Switch
            on={item.statusEmails}
            onChange={(statusEmails) => {
              if (!switchEmails.isPending) switchEmails.mutate({ path: { workspace, id: item.id }, body: { statusEmails } });
            }}
            labelledBy={emailsId}
          />
        </div>
        <span className="text-sm text-mute">{t('feedback.statusEmailsHint')}</span>
      </div>
      <details className="rounded-r2 border border-line">
        <summary className="cursor-pointer px-3.5 py-2.5 text-sm text-mute">{t('feedback.developers')}</summary>
        <div className="flex flex-col gap-3 px-3.5 pb-3.5 text-sm">
          <div className="flex flex-col gap-1">
            <span>
              {t('feedback.siteKey')} <span className="text-mute">{t('feedback.siteKeyHint')}</span>
            </span>
            <CopyText text={item.key} />
          </div>
          <code className="font-mono text-xs break-all text-mute">
            kupro feedback keys update {item.id} --origin <span data-sensitive>{site}</span>
          </code>
          <div className="flex flex-wrap items-center gap-3">
            <span className="min-w-48 flex-1 text-mute">{t('feedback.stopHint')}</span>
            <Button
              className="border-[color-mix(in_srgb,var(--bad)_40%,var(--line))] text-bad"
              disabled={revoke.isPending}
              onClick={() => window.confirm(t('feedback.confirmStop', { site })) && revoke.mutate({ path: { workspace, id: item.id } })}
            >
              {t('feedback.stop')}
            </Button>
          </div>
        </div>
      </details>
    </div>
  );
}

function Question({ label, hint, children }: { label: string; hint: string; children: ReactNode }) {
  return (
    <div className="flex flex-col gap-1.5">
      <span className="font-semibold">{label}</span>
      {children}
      <span className="text-sm text-mute">{hint}</span>
    </div>
  );
}
