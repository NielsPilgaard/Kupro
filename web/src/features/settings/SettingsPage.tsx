import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Navigate, useParams } from '@tanstack/react-router';
import { Check, Copy } from 'lucide-react';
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
  const [os, setOs] = useState<'windows' | 'unix'>(navigator.userAgent.includes('Windows') ? 'windows' : 'unix');
  const shells = [
    { id: 'windows', label: t('settings.installWindows'), command: 'irm https://kupro.dk/install.ps1 | iex' },
    { id: 'unix', label: t('settings.installUnix'), command: 'curl -fsSL https://kupro.dk/install.sh | sh' },
  ] as const;
  const connect = origin === 'https://app.kupro.dk' ? 'kupro install mcp' : `kupro install mcp --url ${origin}`;

  return (
    <section className="flex flex-col gap-3">
      <h2 className="text-lg font-semibold">{t('settings.connectAgent')}</h2>
      <p className="text-sm text-mute">{t('settings.connectAgentHint')}</p>
      <div className="flex flex-col gap-1">
        <span className="text-sm">{t('settings.connectInstall')}</span>
        <div role="tablist" aria-label={t('settings.connectInstall')} className="flex gap-4 border-b border-line">
          {shells.map((shell) => (
            <button
              key={shell.id}
              type="button"
              role="tab"
              aria-selected={os === shell.id}
              onClick={() => setOs(shell.id)}
              className={`-mb-px h-8 border-b-2 text-sm ${os === shell.id ? 'border-acc-ink font-semibold text-ink' : 'border-transparent text-mute hover:text-ink'}`}
            >
              {shell.label}
            </button>
          ))}
        </div>
        <div role="tabpanel" className="mt-1">
          <CopyText text={shells.find((shell) => shell.id === os)?.command ?? ''} />
        </div>
      </div>
      <div className="flex flex-col gap-1">
        <span className="text-sm">{t('settings.connectMcp')}</span>
        <CopyText text={connect} />
        <p className="text-sm text-mute">{t('settings.connectMcpHint')}</p>
      </div>
      <div className="flex flex-col gap-1">
        <span className="text-sm">{t('settings.connectTry')}</span>
        <p className="text-sm text-mute">{t('settings.connectTryHint')}</p>
      </div>
      <details className="flex flex-col gap-1">
        <summary className="cursor-pointer text-sm text-mute hover:text-ink">{t('settings.connectManual')}</summary>
        <div className="mt-2 flex flex-col gap-2">
          <span className="text-sm">{t('settings.connectRemote')}</span>
          <CopyText text={`${origin}/mcp`} />
          <span className="text-sm">{t('settings.connectClaudeCode')}</span>
          <CopyText text={`claude mcp add --transport http kupro ${origin}/mcp`} />
          <p className="text-sm text-mute">{t('settings.connectManualHint')}</p>
        </div>
      </details>
    </section>
  );
}

/** A command or secret in a box, with a button that copies it. */
function CopyText({ text, plain = false }: { text: string; plain?: boolean }) {
  const { t } = useTranslation();
  const [copied, setCopied] = useState(false);
  const copy = async () => {
    await navigator.clipboard.writeText(text);
    setCopied(true);
    setTimeout(() => setCopied(false), 1500);
  };
  return (
    <div className={`flex items-start gap-2 ${plain ? '' : 'rounded-r1 border border-line bg-panel p-2'}`}>
      <code className="min-w-0 flex-1 font-mono text-sm break-all select-all">{text}</code>
      <Button variant="ghost" className="h-6 shrink-0 px-1.5" aria-label={copied ? t('settings.copied') : t('settings.copy')} title={t('settings.copy')} onClick={() => void copy()}>
        {copied ? <Check size={14} strokeWidth={2} aria-hidden="true" className="text-acc-ink" /> : <Copy size={14} strokeWidth={1.5} aria-hidden="true" />}
      </Button>
    </div>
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
          <CopyText text={secret} plain />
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
