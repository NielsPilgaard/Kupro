import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Navigate, useParams } from '@tanstack/react-router';
import { KeyRound } from 'lucide-react';
import { useId, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import {
  createFeedbackKeyMutation,
  getWorkspaceOptions,
  listFeedbackKeysOptions,
  listFeedbackKeysQueryKey,
  listProjectsOptions,
  revokeFeedbackKeyMutation,
  updateFeedbackKeyMutation,
} from '../../api/gen/@tanstack/react-query.gen';
import type { FeedbackKeyResponse, FeedbackPosition, UpdateFeedbackKeyRequest } from '../../api/gen/types.gen';
import { CopyText } from '../../components/CopyText';
import { useToast } from '../../components/Toasts';
import { Button, LabelPill } from '../../components/ui';
import { useDate } from '../../lib/format';
import { SettingsArea } from '../settings/SettingsArea';
import { errorText, keyHint, snippet, splitSites, type SnippetKind } from './feedbackKeys';

const field = 'h-[var(--control)] rounded-r1 border border-line bg-panel px-2.5';
const labelled = 'flex flex-col gap-1 text-sm';

/**
 * `/w/:workspace/settings/feedback` (task 047 §4, prototype 05): the publishable keys a site's feedback widget sends
 * with, each key's button, and the code that embeds it. Owners only, as the endpoints are. Parity: `kupro feedback keys`.
 */
export function FeedbackSettingsPage() {
  const { t } = useTranslation();
  const { workspace } = useParams({ strict: false }) as { workspace: string };
  const path = { workspace };
  const { data: info } = useQuery(getWorkspaceOptions({ path }));
  const owner = info?.role === 'owner';
  const keys = useQuery({
    ...listFeedbackKeysOptions({ path }),
    enabled: owner,
  });
  const [created, setCreated] = useState<FeedbackKeyResponse | null>(null);

  // The menu hides the page from others, so an old link goes to the profile.
  if (info && !owner) return <Navigate to="/w/$workspace/settings/profile" params={{ workspace }} replace />;
  const active = keys.data?.filter((k) => !k.revokedAt) ?? [];

  return (
    <SettingsArea title={t('feedback.title')}>
      <main className="mx-auto flex w-full max-w-4xl min-w-0 flex-col gap-7 overflow-auto p-6 max-sm:p-4">
        <section className="flex flex-col gap-1">
          <h2 className="text-lg font-semibold">{t('feedback.button')}</h2>
          <p className="text-sm text-mute">
            {t('feedback.lede')} <LabelPill name="feedback" />
          </p>
        </section>
        <section className="flex flex-col gap-3" aria-labelledby="feedback-keys">
          <div>
            <h2 id="feedback-keys" className="text-lg font-semibold">
              {t('feedback.keys')} {keys.data && <span className="text-base font-normal text-mute">{keys.data.length}</span>}
            </h2>
            <p className="text-sm text-mute">{t('feedback.keysHint')}</p>
          </div>
          {keys.isError && (
            <p role="alert" className="text-bad">
              {t('feedback.loadFailed')}
            </p>
          )}
          {keys.isPending && owner && <p className="text-mute">{t('common.loading')}</p>}
          {keys.data && keys.data.length > 0 && <KeyTable workspace={workspace} keys={keys.data} />}
          {created ? (
            <div className="flex flex-col gap-2 rounded-r2 border border-acc-ink p-3" data-testid="feedback-key-created">
              <span className="text-sm font-semibold">{t('feedback.created', { name: created.name })}</span>
              <CopyText text={created.key} plain />
              <div>
                <Button variant="ghost" onClick={() => setCreated(null)}>
                  {t('feedback.another')}
                </Button>
              </div>
            </div>
          ) : (
            owner && <CreateKey workspace={workspace} onCreated={setCreated} />
          )}
        </section>
        {active.length > 0 && <Embed keys={active} preferred={created?.id} />}
      </main>
    </SettingsArea>
  );
}

function useRefreshKeys(workspace: string) {
  const qc = useQueryClient();
  return () =>
    void qc.invalidateQueries({
      queryKey: listFeedbackKeysQueryKey({ path: { workspace } }),
    });
}

function CreateKey({ workspace, onCreated }: { workspace: string; onCreated: (key: FeedbackKeyResponse) => void }) {
  const { t } = useTranslation();
  const refresh = useRefreshKeys(workspace);
  const { data: projects } = useQuery(listProjectsOptions({ path: { workspace } }));
  const [name, setName] = useState('');
  const [project, setProject] = useState('');
  const [sites, setSites] = useState('');
  const chosen = project || projects?.[0]?.key || '';
  const create = useMutation({
    ...createFeedbackKeyMutation(),
    onSuccess: (key) => {
      setName('');
      setSites('');
      onCreated(key);
      refresh();
    },
  });
  const origins = splitSites(sites);
  const ready = !!name.trim() && !!chosen && origins.length > 0;

  return (
    <form
      className="grid grid-cols-[repeat(auto-fit,minmax(11rem,1fr))] items-end gap-3 rounded-r2 border border-line bg-panel p-4"
      onSubmit={(e) => {
        e.preventDefault();
        if (ready)
          create.mutate({
            path: { workspace },
            body: { name: name.trim(), project: chosen, origins },
          });
      }}
    >
      <label className={labelled}>
        {t('feedback.name')}
        <input value={name} onChange={(e) => setName(e.target.value)} placeholder={t('feedback.namePlaceholder')} maxLength={100} className={field} />
      </label>
      <label className={labelled}>
        {t('feedback.project')}
        <select value={chosen} onChange={(e) => setProject(e.target.value)} className={field}>
          {projects?.map((p) => (
            <option key={p.key} value={p.key}>
              {p.key} · {p.name}
            </option>
          ))}
        </select>
      </label>
      <label className={`${labelled} col-span-full`}>
        {t('feedback.sites')}
        <input value={sites} onChange={(e) => setSites(e.target.value)} placeholder="example.com, app.example.com" className={field} />
        <span className="text-mute">{t('feedback.sitesHint')}</span>
      </label>
      {create.isError && (
        <p role="alert" className="col-span-full text-sm text-bad">
          {errorText(t, create.error)}
        </p>
      )}
      <div className="col-span-full flex flex-wrap items-center gap-2">
        <code className="min-w-0 flex-1 font-mono text-xs break-all text-mute">
          kupro feedback keys create --project {chosen || 'KEY'} --origin {origins[0] ?? 'example.com'}
        </code>
        <Button variant="primary" type="submit" disabled={!ready || create.isPending}>
          <KeyRound size={16} strokeWidth={1.5} aria-hidden="true" />
          {t('feedback.create')}
        </Button>
      </div>
    </form>
  );
}

function KeyTable({ workspace, keys }: { workspace: string; keys: FeedbackKeyResponse[] }) {
  const { t } = useTranslation();
  const date = useDate();
  const toast = useToast();
  const refresh = useRefreshKeys(workspace);
  const [editing, setEditing] = useState<string | null>(null);
  const revoke = useMutation({
    ...revokeFeedbackKeyMutation(),
    onError: (error) => toast.error(errorText(t, error)),
    onSettled: refresh,
  });
  const th = 'h-[var(--row)] border-b border-line px-3 text-left text-sm font-semibold whitespace-nowrap text-mute';
  // Below sm the rows stack (name and project, then sites, then actions), so nothing scrolls sideways at 360 px.
  const td = 'border-b border-line px-3 py-2 align-top max-sm:block max-sm:border-0 max-sm:py-1';

  return (
    <div className="overflow-auto rounded-r2 border border-line bg-panel">
      <table className="w-full border-collapse max-sm:block">
        <thead className="max-sm:hidden">
          <tr>
            <th className={th}>{t('feedback.name')}</th>
            <th className={th}>{t('feedback.project')}</th>
            <th className={th}>{t('feedback.sites')}</th>
            <th className={`${th} max-sm:hidden`}>{t('feedback.lastReport')}</th>
            <th className={th}>
              <span className="sr-only">{t('feedback.actions')}</span>
            </th>
          </tr>
        </thead>
        <tbody className="max-sm:block">
          {keys.map((key) => (
            <KeyRows key={key.id} open={editing === key.id} onClose={() => setEditing(null)} workspace={workspace} item={key}>
              <tr
                className={`max-sm:grid max-sm:grid-cols-[1fr_auto] max-sm:border-b max-sm:border-line max-sm:py-1 ${key.revokedAt ? 'text-mute' : ''}`}
                data-testid="feedback-key"
              >
                <td className={td}>
                  <div className="font-semibold">{key.name}</div>
                  <div className="font-mono text-xs text-mute">{keyHint(key.key)}</div>
                </td>
                <td className={`${td} font-mono`}>{key.project}</td>
                <td className={`${td} text-mute max-sm:col-span-2`}>{key.origins.map((o) => o.replace(/^https:\/\//, '')).join(', ')}</td>
                <td className={`${td} whitespace-nowrap text-mute max-sm:hidden`}>{key.lastUsedAt ? date(key.lastUsedAt) : t('feedback.never')}</td>
                <td className={`${td} text-right whitespace-nowrap max-sm:col-span-2 max-sm:text-left`}>
                  {key.revokedAt ? (
                    <span className="text-sm">{t('feedback.revoked', { date: date(key.revokedAt) })}</span>
                  ) : (
                    <>
                      <Button
                        variant="ghost"
                        className="h-7 px-2"
                        aria-expanded={editing === key.id}
                        onClick={() => setEditing(editing === key.id ? null : key.id)}
                      >
                        {t('common.edit')}
                      </Button>
                      <Button
                        variant="ghost"
                        className="h-7 px-2 text-bad"
                        disabled={revoke.isPending}
                        onClick={() => window.confirm(t('feedback.confirmRevoke', { name: key.name })) && revoke.mutate({ path: { workspace, id: key.id } })}
                      >
                        {t('feedback.revoke')}
                      </Button>
                    </>
                  )}
                </td>
              </tr>
            </KeyRows>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function KeyRows({
  open,
  onClose,
  workspace,
  item,
  children,
}: {
  open: boolean;
  onClose: () => void;
  workspace: string;
  item: FeedbackKeyResponse;
  children: ReactNode;
}) {
  return (
    <>
      {children}
      {open && (
        <tr className="max-sm:block">
          <td colSpan={5} className="border-b border-line bg-bg p-4 max-sm:block">
            <EditKey workspace={workspace} item={item} onClose={onClose} />
          </td>
        </tr>
      )}
    </>
  );
}

/** The accent the widget uses when the key has none: Kupro's own, read from the tokens. */
const ownAccent = () => getComputedStyle(document.documentElement).getPropertyValue('--acc').trim();

/** A key's name, sites and button (§4: floating or the host's own button, which corner, its text and colour). */
function EditKey({ workspace, item, onClose }: { workspace: string; item: FeedbackKeyResponse; onClose: () => void }) {
  const { t } = useTranslation();
  const id = useId();
  const refresh = useRefreshKeys(workspace);
  const look = item.appearance;
  const [name, setName] = useState(item.name);
  const [sites, setSites] = useState(item.origins.join(', '));
  const [floating, setFloating] = useState(look.trigger === 'floating');
  const [position, setPosition] = useState<FeedbackPosition>(look.position);
  const [text, setText] = useState(look.buttonText ?? '');
  const [accent, setAccent] = useState<string | null>(look.accent);
  const update = useMutation({
    ...updateFeedbackKeyMutation(),
    onSuccess: () => {
      refresh();
      onClose();
    },
  });
  const origins = splitSites(sites);

  const save = () => {
    // Only what changed is sent; an empty text or colour goes back to the widget's own.
    const body: UpdateFeedbackKeyRequest = {};
    if (name.trim() !== item.name) body.name = name.trim();
    if (origins.join(',') !== item.origins.join(',')) body.origins = origins;
    if ((floating ? 'floating' : 'none') !== look.trigger) body.trigger = floating ? 'floating' : 'none';
    if (position !== look.position) body.position = position;
    if (text.trim() !== (look.buttonText ?? '')) body.buttonText = text.trim();
    if ((accent ?? '') !== (look.accent ?? '')) body.accent = accent ?? '';
    if (Object.keys(body).length === 0) return onClose();
    update.mutate({ path: { workspace, id: item.id }, body });
  };

  return (
    <form
      aria-label={t('feedback.editKey', { name: item.name })}
      className="grid grid-cols-[repeat(auto-fit,minmax(11rem,1fr))] items-end gap-3"
      onSubmit={(e) => {
        e.preventDefault();
        if (name.trim() && origins.length > 0) save();
      }}
    >
      <label className={labelled}>
        {t('feedback.name')}
        <input value={name} onChange={(e) => setName(e.target.value)} maxLength={100} className={field} />
      </label>
      <label className={`${labelled} col-span-full`}>
        {t('feedback.sites')}
        <input value={sites} onChange={(e) => setSites(e.target.value)} className={field} />
      </label>
      <fieldset className="col-span-full flex flex-col gap-3 border-t border-line pt-3">
        <legend className="pr-2 text-sm font-semibold">{t('feedback.appearance')}</legend>
        <div className="flex items-start gap-3">
          <Switch on={floating} onChange={setFloating} labelledBy={`${id}-floating`} />
          <div className="flex flex-col">
            <span id={`${id}-floating`}>{t('feedback.floating')}</span>
            <span className="text-sm text-mute">{t(floating ? 'feedback.floatingOn' : 'feedback.floatingOff')}</span>
          </div>
        </div>
        {floating && (
          <div className="grid grid-cols-[repeat(auto-fit,minmax(11rem,1fr))] items-end gap-3">
            <div className={labelled} role="group" aria-labelledby={`${id}-position`}>
              <span id={`${id}-position`}>{t('feedback.position')}</span>
              <div className="inline-flex w-fit rounded-r1 bg-sunk p-0.5">
                {(['bottomRight', 'bottomLeft'] as const).map((p) => (
                  <button
                    key={p}
                    type="button"
                    aria-pressed={position === p}
                    onClick={() => setPosition(p)}
                    className="h-[calc(var(--control)-4px)] rounded-r1 px-3 text-sm text-mute aria-pressed:bg-panel aria-pressed:font-semibold aria-pressed:text-ink"
                  >
                    {t(`feedback.positions.${p}`)}
                  </button>
                ))}
              </div>
            </div>
            <label className={labelled}>
              {t('feedback.buttonText')}
              <input value={text} onChange={(e) => setText(e.target.value)} placeholder={t('feedback.buttonTextDefault')} maxLength={40} className={field} />
            </label>
            <div className={labelled}>
              <span id={`${id}-accent`}>{t('feedback.accent')}</span>
              <div className="flex h-[var(--control)] items-center gap-2">
                <Switch on={accent !== null} onChange={(on) => setAccent(on ? (look.accent ?? ownAccent()) : null)} labelledBy={`${id}-accent`} />
                {accent !== null ? (
                  <input
                    type="color"
                    value={accent}
                    onChange={(e) => setAccent(e.target.value)}
                    aria-label={t('feedback.accentPick')}
                    className="h-[var(--control)] w-12 cursor-pointer rounded-r1 border border-line bg-panel p-0.5"
                  />
                ) : (
                  <span className="text-sm text-mute">{t('feedback.accentDefault')}</span>
                )}
              </div>
            </div>
          </div>
        )}
        <p className="text-sm text-mute">{t('feedback.appearanceHint')}</p>
      </fieldset>
      {update.isError && (
        <p role="alert" className="col-span-full text-sm text-bad">
          {errorText(t, update.error)}
        </p>
      )}
      <div className="col-span-full flex justify-end gap-2">
        <Button variant="ghost" onClick={onClose}>
          {t('common.cancel')}
        </Button>
        <Button variant="primary" type="submit" disabled={!name.trim() || origins.length === 0 || update.isPending}>
          {t('common.save')}
        </Button>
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

/** The code that puts the widget on a site, for one of the active keys. */
function Embed({ keys, preferred }: { keys: FeedbackKeyResponse[]; preferred?: string }) {
  const { t, i18n } = useTranslation();
  const [kind, setKind] = useState<SnippetKind>('npm');
  const [picked, setPicked] = useState<string | null>(null);
  const key = keys.find((k) => k.id === (picked ?? preferred)) ?? keys[0]!;
  const code = snippet(kind, {
    endpoint: `${window.location.origin}/api/v1/feedback`,
    key: key.key,
    locale: i18n.language.startsWith('da') ? 'da' : 'en',
  });
  const kinds: [SnippetKind, string][] = [
    ['npm', 'npm'],
    ['module', t('feedback.module')],
  ];

  return (
    <section className="flex flex-col gap-3" aria-labelledby="feedback-embed">
      <h2 id="feedback-embed" className="text-lg font-semibold">
        {t('feedback.embed')}
      </h2>
      <div className="flex flex-wrap items-end gap-3">
        {keys.length > 1 && (
          <label className={labelled}>
            {t('feedback.embedKey')}
            <select value={key.id} onChange={(e) => setPicked(e.target.value)} className={field}>
              {keys.map((k) => (
                <option key={k.id} value={k.id}>
                  {k.name}
                </option>
              ))}
            </select>
          </label>
        )}
        <div role="tablist" aria-label={t('feedback.embed')} className="inline-flex rounded-r1 bg-sunk p-0.5">
          {kinds.map(([k, label]) => (
            <button
              key={k}
              type="button"
              role="tab"
              aria-selected={kind === k}
              onClick={() => setKind(k)}
              className="h-[calc(var(--control)-4px)] rounded-r1 px-3 text-sm text-mute aria-selected:bg-panel aria-selected:font-semibold aria-selected:text-ink"
            >
              {label}
            </button>
          ))}
        </div>
      </div>
      <div role="tabpanel" data-testid="feedback-snippet">
        <CopyText text={code} />
      </div>
      <p className="text-sm text-mute">{t(kind === 'npm' ? 'feedback.npmHint' : 'feedback.moduleHint')}</p>
      <p className="text-sm text-mute">{t('feedback.sensitive')}</p>
    </section>
  );
}
