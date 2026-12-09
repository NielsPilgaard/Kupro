import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Navigate, useParams } from '@tanstack/react-router';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { ExportResponse, WorkspaceSummary } from '../../api/gen/types.gen';
import {
  createApiTokenMutation,
  createExportMutation,
  getMeOptions,
  getMeQueryKey,
  listApiTokensOptions,
  listApiTokensQueryKey,
  listExportsOptions,
  listExportsQueryKey,
  listWorkspacesOptions,
  revokeApiTokenMutation,
  updateMeMutation,
} from '../../api/gen/@tanstack/react-query.gen';
import { Button } from '../../components/ui';
import { VoiceSettings } from '../voice/VoiceSettings';
import { useDate, useDateTime } from '../../lib/format';
import { SettingsArea } from './SettingsArea';

/**
 * `/settings`: the way in from outside a workspace. With a workspace it opens Profile in that workspace's Settings
 * area (task 046); a fresh account without one gets profile and tokens on a bare page.
 */
export function SettingsPage() {
  const { t } = useTranslation();
  const { data: workspaces, isPending } = useQuery(listWorkspacesOptions());
  if (isPending) return null;
  if (workspaces?.[0]) return <Navigate to="/w/$workspace/settings/profile" params={{ workspace: workspaces[0].slug }} replace />;
  return (
    <main className="mx-auto flex w-full max-w-2xl flex-col gap-8 overflow-auto p-6">
      <h1 className="font-display text-xl font-bold">{t('settings.title')}</h1>
      <Profile />
      <ConnectAgent />
      <Tokens />
    </main>
  );
}

const page = 'mx-auto flex w-full max-w-2xl min-w-0 flex-col gap-8 overflow-auto p-6 max-sm:p-4';

/** Settings → Profile: name, email and language. */
export function ProfilePage() {
  const { t } = useTranslation();
  return (
    <SettingsArea title={t('settings.profile')}>
      <main className={page}>
        <Profile />
      </main>
    </SettingsArea>
  );
}

/** Settings → API tokens and agents: connect an agent, and the tokens the CLI, CI and agents use. */
export function AgentsPage() {
  const { t } = useTranslation();
  return (
    <SettingsArea title={t('nav.agents')}>
      <main className={page}>
        <ConnectAgent />
        <Tokens />
      </main>
    </SettingsArea>
  );
}

/** Settings → Voice: the talk button and when sure changes apply (task 036). */
export function VoicePage() {
  const { t } = useTranslation();
  const { data: me } = useQuery(getMeOptions());
  return (
    <SettingsArea title={t('nav.voice')}>
      <main className={page}>{me && <VoiceSettings me={me} />}</main>
    </SettingsArea>
  );
}

/** Settings → Exports: every workspace the person owns (task 016). */
export function ExportsPage() {
  const { t } = useTranslation();
  const { data: workspaces } = useQuery(listWorkspacesOptions());
  const { workspace } = useParams({ strict: false }) as { workspace: string };
  const owned = workspaces?.filter((w) => w.role === 'owner') ?? [];
  // Only owners export; the menu hides the page from others, so an old link goes to the profile.
  if (workspaces && owned.length === 0) return <Navigate to="/w/$workspace/settings/profile" params={{ workspace }} replace />;
  return (
    <SettingsArea title={t('nav.exports')}>
      <main className={page}>
        <section className="flex flex-col gap-3">
          <h2 className="text-lg font-semibold">{t('settings.exports')}</h2>
          <p className="text-sm text-mute">{t('settings.exportsHint')}</p>
          {owned.map((w) => (
            <WorkspaceExports key={w.slug} workspace={w} />
          ))}
        </section>
      </main>
    </SettingsArea>
  );
}

function Profile() {
  const { t, i18n } = useTranslation();
  const qc = useQueryClient();
  const { data: me } = useQuery(getMeOptions());
  const update = useMutation({
    ...updateMeMutation(),
    onSuccess: (profile) => {
      qc.setQueryData(getMeQueryKey(), profile);
      void i18n.changeLanguage(profile.locale);
    },
  });
  if (!me) return null;
  return (
    <section className="flex flex-col gap-3">
      <h2 className="text-lg font-semibold">{t('settings.profile')}</h2>
      <p className="text-mute">
        {me.displayName} · {me.email}
      </p>
      <label className="flex items-center gap-3">
        <span className="w-32 text-sm">{t('settings.language')}</span>
        <select
          value={me.locale}
          onChange={(e) => update.mutate({ body: { locale: e.target.value } })}
          className="h-[var(--control)] rounded-r1 border border-line bg-panel px-2"
        >
          <option value="en">English</option>
          <option value="da">Dansk</option>
        </select>
      </label>
    </section>
  );
}

/** The two commands from nothing to an agent managing issues (ADR-018). Anywhere but the hosted app, the CLI needs this server's URL. */
function ConnectAgent() {
  const { t } = useTranslation();
  const origin = window.location.origin;
  const install = navigator.userAgent.includes('Windows')
    ? 'irm https://kupro.dk/install.ps1 | iex'
    : 'curl -fsSL https://kupro.dk/install.sh | sh';
  const connect = origin === 'https://app.kupro.dk' ? 'kupro install mcp' : `kupro install mcp --url ${origin}`;
  const steps = [
    { label: t('settings.connectInstall'), command: install },
    { label: t('settings.connectMcp'), command: connect },
    { label: t('settings.connectRemote'), command: `${origin}/mcp` },
  ];

  return (
    <section className="flex flex-col gap-3">
      <h2 className="text-lg font-semibold">{t('settings.connectAgent')}</h2>
      <p className="text-sm text-mute">{t('settings.connectAgentHint')}</p>
      {steps.map((step) => (
        <div key={step.label} className="flex flex-col gap-1">
          <span className="text-sm">{step.label}</span>
          <code className="rounded-r1 border border-line bg-panel p-2 font-mono text-sm break-all select-all">{step.command}</code>
        </div>
      ))}
    </section>
  );
}

function Tokens() {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const date = useDate();
  const { data: tokens } = useQuery(listApiTokensOptions());
  const [name, setName] = useState('');
  const [secret, setSecret] = useState<string | null>(null);
  const refresh = () => void qc.invalidateQueries({ queryKey: listApiTokensQueryKey() });
  const create = useMutation({
    ...createApiTokenMutation(),
    onSuccess: (created) => {
      setSecret(created.secret);
      setName('');
      refresh();
    },
  });
  const revoke = useMutation({
    ...revokeApiTokenMutation(),
    onSettled: refresh,
  });

  return (
    <section className="flex flex-col gap-3">
      <h2 className="text-lg font-semibold">{t('settings.tokens')}</h2>
      <p className="text-sm text-mute">{t('settings.tokensHint')}</p>
      {secret && (
        <div className="flex flex-col gap-1 rounded-r2 border border-acc-ink p-3">
          <span className="text-sm font-semibold">{t('settings.tokenOnce')}</span>
          <code className="font-mono text-sm break-all select-all">{secret}</code>
        </div>
      )}
      <form
        className="flex gap-2"
        onSubmit={(e) => {
          e.preventDefault();
          if (name.trim()) create.mutate({ body: { name: name.trim(), kind: 'personal' } });
        }}
      >
        <input
          value={name}
          onChange={(e) => setName(e.target.value)}
          placeholder={t('settings.tokenName')}
          aria-label={t('settings.tokenName')}
          className="h-[var(--control)] flex-1 rounded-r1 border border-line bg-panel px-2"
        />
        <Button variant="primary" type="submit" disabled={!name.trim()}>
          {t('settings.createToken')}
        </Button>
      </form>
      <ul className="flex flex-col">
        {tokens?.map((token) => (
          <li key={token.id} className="flex h-[var(--row)] items-center gap-3 border-b border-line">
            <span className="font-mono text-sm text-mute">{token.hint}</span>
            <span className="min-w-0 flex-1 truncate">
              {token.name}
              {token.agentName && <span className="text-mute"> · {token.agentName}</span>}
            </span>
            <span className="text-sm text-mute">
              {token.lastUsedAt ? t('settings.lastUsed', { date: date(token.lastUsedAt) }) : t('settings.neverUsed')}
            </span>
            <Button variant="ghost" className="h-7 px-2 text-bad" onClick={() => revoke.mutate({ path: { id: token.id } })}>
              {t('settings.revoke')}
            </Button>
          </li>
        ))}
      </ul>
    </section>
  );
}

/** One owned workspace: start an export, and download recent ones while their link works (task 016). */
function WorkspaceExports({ workspace }: { workspace: WorkspaceSummary }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const dateTime = useDateTime();
  const path = { workspace: workspace.slug };
  const { data: exports } = useQuery({
    ...listExportsOptions({ path }),
    // Poll while one builds; download links last 15 minutes, so refresh them now and then too.
    refetchInterval: (query) => (query.state.data?.some((e) => e.state === 'building') ? 2000 : 10 * 60 * 1000),
  });
  const start = useMutation({
    ...createExportMutation(),
    onSettled: () => void qc.invalidateQueries({ queryKey: listExportsQueryKey({ path }) }),
  });
  const building = exports?.some((e) => e.state === 'building') ?? false;

  return (
    <div className="flex flex-col gap-2 rounded-r2 border border-line p-3">
      <div className="flex items-center gap-3">
        <span className="min-w-0 flex-1 truncate font-semibold">{workspace.name}</span>
        <Button onClick={() => start.mutate({ path })} disabled={building || start.isPending}>
          {building ? t('settings.exportBuilding') : t('settings.exportStart')}
        </Button>
      </div>
      {start.isError && <p className="text-sm text-bad">{t('settings.exportFailed')}</p>}
      {exports && exports.length > 0 && (
        <ul className="flex flex-col">
          {exports.map((e) => (
            <li key={e.id} className="flex h-[var(--row)] items-center gap-3 border-b border-line text-sm last:border-b-0">
              <span className="flex-1">{dateTime(e.createdAt)}</span>
              <ExportState export={e} />
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

function ExportState({ export: e }: { export: ExportResponse }) {
  const { t } = useTranslation();
  if (e.state === 'building') return <span className="text-mute">{t('settings.exportBuilding')}</span>;
  if (e.state === 'failed') return <span className="text-bad">{t('settings.exportFailed')}</span>;
  return (
    <a href={e.downloadUrl ?? undefined} className="text-acc-ink underline">
      {t('settings.exportDownload', { size: formatSize(e.size ?? 0) })}
    </a>
  );
}

function formatSize(bytes: number) {
  return bytes < 1024 * 1024 ? `${Math.max(1, Math.round(bytes / 1024))} KB` : `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}
