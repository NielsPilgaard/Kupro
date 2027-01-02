import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, Navigate, useNavigate, useParams, useSearch } from '@tanstack/react-router';
import { useState, type FormEvent, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import {
  acceptInviteMutation,
  createProjectMutation,
  createWorkspaceMutation,
  getBetaStatusOptions,
  getBetaStatusQueryKey,
  getMeOptions,
  getWorkspaceOptions,
  joinWaitlistSignedInMutation,
  listInvitesOptions,
  listInvitesQueryKey,
  listProjectsOptions,
  listProjectsQueryKey,
  listWorkspacesOptions,
  listWorkspacesQueryKey,
} from '../../api/gen/@tanstack/react-query.gen';
import type { BetaStatus, InviteResponse } from '../../api/gen/types.gen';
import { Topbar } from '../../app/AppShell';
import { signOut } from '../../auth/auth';
import { Button } from '../../components/ui';
import { Wordmark } from '../../components/Wordmark';
import { cleanKey, freeKeyOf, slugOf } from '../../lib/format';

/** `/`: the invite an email linked to, else your workspace, or onboarding when you have none. */
export function HomePage() {
  const { t } = useTranslation();
  const { invite } = useSearch({ strict: false }) as { invite?: string };
  const { data: workspaces, isPending } = useQuery(listWorkspacesOptions());
  const { data: invites, isPending: findingInvite } = useQuery({ ...listInvitesOptions(), enabled: !!invite });
  if (isPending || (invite && findingInvite)) return null;
  const linked = invite && invites?.find((i) => i.memberId === invite);
  if (linked) {
    return (
      <Centered>
        <Wordmark />
        <h1 className="font-display text-2xl font-bold">{t('onboarding.inviteTitle')}</h1>
        <Invites invites={[linked]} />
        <ToKupro />
      </Centered>
    );
  }
  // For another address, withdrawn or already accepted: say so, or they end up in a workspace they weren't invited to.
  if (invite && invites) {
    return (
      <Centered>
        <Wordmark />
        <h1 className="font-display text-2xl font-bold">{t('onboarding.inviteUnavailableTitle')}</h1>
        <p className="text-mute">{t('onboarding.inviteUnavailable')}</p>
        <SignedInAs />
        <ToKupro />
      </Centered>
    );
  }
  const first = workspaces?.[0];
  return first ? <Navigate to="/w/$workspace" params={{ workspace: first.slug }} replace /> : <Onboarding />;
}

function ToKupro() {
  const { t } = useTranslation();
  return (
    <Link to="/" className="self-start text-acc-ink underline">
      {t('beta.toKupro')}
    </Link>
  );
}

/** An invite belongs to one account, so say which one is signed in. */
export function SignedInAs() {
  const { t } = useTranslation();
  const { data: me } = useQuery(getMeOptions());
  if (!me) return null;
  return (
    <p className="text-sm text-mute">
      <span data-sensitive>{t('beta.signedInAs', { email: me.email })}</span>{' '}
      <button type="button" className="text-acc-ink underline" onClick={() => void signOut()}>
        {t('auth.signOut')}
      </button>
    </p>
  );
}

/** `/w/:workspace`: first project's issues, or a prompt to create one. */
export function WorkspaceIndexPage() {
  const { workspace } = useParams({ strict: false }) as { workspace: string };
  const { data: projects, isPending } = useQuery(listProjectsOptions({ path: { workspace } }));
  if (isPending) return null;
  const first = projects?.[0];
  return first ? (
    <Navigate to="/w/$workspace/p/$project" params={{ workspace, project: first.key }} search={{ view: 'list' }} replace />
  ) : (
    <Navigate to="/w/$workspace/new-project" params={{ workspace }} replace />
  );
}

function Invites({ invites }: { invites: InviteResponse[] }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const navigate = useNavigate();
  const accept = useMutation({
    ...acceptInviteMutation(),
    onSuccess: async (w) => {
      void qc.invalidateQueries({ queryKey: listWorkspacesQueryKey() });
      // Replace: Back must not return to a used invite. Refresh the invites only once this page is gone.
      await navigate({ to: '/w/$workspace', params: { workspace: w.slug }, replace: true });
      void qc.invalidateQueries({ queryKey: listInvitesQueryKey() });
    },
  });
  const code = (accept.error as { code?: string } | null)?.code;
  return (
    <div className="flex w-full flex-col gap-2">
      {invites.map((invite) => (
        <div key={invite.memberId} className="flex items-center gap-3 rounded-r2 border border-line bg-panel p-3">
          <span data-sensitive className="flex-1">{t('onboarding.invited', { name: invite.workspaceName })}</span>
          <Button variant="primary" disabled={accept.isPending} onClick={() => accept.mutate({ path: { memberId: invite.memberId } })}>
            {t('onboarding.join')}
          </Button>
        </div>
      ))}
      {accept.isError && (
        <p role="alert" className="text-sm text-bad">
          {t(code === 'guest_limit_reached' ? 'onboarding.joinGuestLimit' : 'onboarding.joinFailed')}
        </p>
      )}
    </div>
  );
}

function Onboarding() {
  const { t } = useTranslation();
  const { data: invites } = useQuery(listInvitesOptions());
  // Hosted Kupro's private beta (task 040): without an invite, the form gives way to the waitlist.
  const { data: beta, isError: betaUnknown } = useQuery(getBetaStatusOptions());
  const gated = beta?.canCreateWorkspace === false;

  return (
    <Centered>
      <Wordmark />
      <h1 className="font-display text-2xl font-bold">{t(gated ? 'beta.title' : 'onboarding.title')}</h1>
      {invites && invites.length > 0 && <Invites invites={invites} />}
      {/* Unknown status: the form, and the API's answer decides. */}
      {(beta || betaUnknown) && (gated && beta ? <PrivateBeta status={beta} /> : <CreateWorkspaceForm />)}
    </Centered>
  );
}

/** Name in, workspace out: the slug follows the name. */
export function CreateWorkspaceForm() {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const navigate = useNavigate();
  const [name, setName] = useState('');
  const slug = slugOf(name);
  const create = useMutation({
    ...createWorkspaceMutation(),
    onSuccess: (w) => {
      void qc.invalidateQueries({ queryKey: listWorkspacesQueryKey() });
      void qc.invalidateQueries({ queryKey: getBetaStatusQueryKey() });
      void navigate({ to: '/w/$workspace', params: { workspace: w.slug } });
    },
    onError: () => void qc.invalidateQueries({ queryKey: getBetaStatusQueryKey() }),
  });
  const code = (create.error as { code?: string } | null)?.code;

  return (
    <SimpleForm
      label={t('onboarding.workspaceName')}
      hint={slug ? t('onboarding.slug', { slug }) : t('onboarding.workspaceHint')}
      sensitive={!!slug}
      value={name}
      onChange={setName}
      submit={t('onboarding.create')}
      busy={create.isPending}
      error={create.isError ? t(code === 'beta_invite_required' ? 'beta.inviteRequired' : 'onboarding.slugTaken') : undefined}
      onSubmit={() => slug.length >= 2 && create.mutate({ body: { name: name.trim(), slug } })}
    />
  );
}

/** No invite yet: Kupro is in private beta. One click puts the account email on the waitlist. */
function PrivateBeta({ status }: { status: BetaStatus }) {
  const { t, i18n } = useTranslation();
  const qc = useQueryClient();
  const { data: me } = useQuery(getMeOptions());
  const email = me?.email ?? '';
  const join = useMutation({
    ...joinWaitlistSignedInMutation(),
    onSuccess: (next) => qc.setQueryData(getBetaStatusQueryKey(), next),
  });

  return (
    <div className="flex w-full flex-col gap-3" data-testid="private-beta">
      <p className="text-mute">{t('beta.lede')}</p>
      {!status.onWaitlist ? (
        <>
          <Button
            variant="primary"
            className="self-start"
            disabled={join.isPending || !me}
            onClick={() =>
              join.mutate({ body: { language: i18n.language === 'da' ? 'da' : 'en', consentText: t('beta.consent', { email }) } })
            }
          >
            {t('beta.join')}
          </Button>
          <p data-sensitive className="text-sm text-mute">{t('beta.consent', { email })}</p>
          {join.isError && <p className="text-sm text-bad">{t('beta.joinFailed')}</p>}
        </>
      ) : (
        <p data-sensitive={!status.waitlistConfirmed || undefined} className="rounded-r2 border border-line bg-panel p-3" role="status">
          {status.waitlistConfirmed ? t('beta.onList') : t('beta.checkInbox', { email })}
        </p>
      )}
      <p className="text-sm text-mute">{t('beta.memberInvites')}</p>
    </div>
  );
}

export function NewProjectPage() {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const navigate = useNavigate();
  const { workspace } = useParams({ strict: false }) as { workspace: string };
  const [name, setName] = useState('');
  // The key follows the name until the user types one of their own.
  const [typedKey, setTypedKey] = useState<string>();
  // A new workspace's first screen also offers an import; only owners can start one (task 023).
  const { data: projects } = useQuery(listProjectsOptions({ path: { workspace } }));
  const taken = new Set(projects?.map((p) => p.key));
  const key = typedKey ?? freeKeyOf(name, taken);
  const keyTaken = taken.has(key);
  const { data: info } = useQuery(getWorkspaceOptions({ path: { workspace } }));
  const empty = projects?.length === 0 && info?.role === 'owner';
  const create = useMutation({
    ...createProjectMutation(),
    onSuccess: (p) => {
      void qc.invalidateQueries({ queryKey: listProjectsQueryKey({ path: { workspace } }) });
      void navigate({ to: '/w/$workspace/p/$project', params: { workspace, project: p.key }, search: { view: 'list' } });
    },
  });

  return (
    <>
      <Topbar crumbs={[t('nav.newProject')]} />
      <Centered>
        <h1 className="font-display text-2xl font-bold">{t('project.newTitle')}</h1>
        <SimpleForm
          label={t('project.name')}
          hint={key.length >= 2 ? t('project.keyHint', { key }) : t('project.nameHint')}
          sensitive={key.length >= 2}
          value={name}
          onChange={(v) => {
            setName(v);
            create.reset();
          }}
          submit={t('project.create')}
          busy={create.isPending}
          error={keyTaken || create.isError ? t('project.keyTaken', { key }) : undefined}
          onSubmit={() => key.length >= 2 && !keyTaken && create.mutate({ path: { workspace }, body: { key, name: name.trim() } })}
        >
          <label className="flex flex-col gap-1">
            <span className="text-sm font-semibold 2xl:text-md">{t('project.key')}</span>
            <input
              value={key}
              onChange={(e) => {
                setTypedKey(cleanKey(e.target.value));
                create.reset();
              }}
              className="h-[var(--control)] rounded-r1 border border-line bg-panel px-2 font-mono uppercase 2xl:h-10 2xl:px-3 2xl:text-lg"
            />
          </label>
        </SimpleForm>
        {empty && (
          <p className="text-sm text-mute">
            {t('imports.emptyPrompt')}{' '}
            <Link to="/w/$workspace/imports/new" params={{ workspace }} className="text-acc-ink underline">
              {t('imports.emptyAction')}
            </Link>
          </p>
        )}
      </Centered>
    </>
  );
}

export function Centered({ children }: { children: ReactNode }) {
  return (
    <main className="mx-auto flex w-full max-w-md flex-1 flex-col items-center justify-center gap-6 p-4 2xl:max-w-lg 3xl:max-w-xl 3xl:gap-8">
      {children}
    </main>
  );
}

function SimpleForm(props: {
  label: string;
  hint: string;
  /** The hint or error repeats what was typed. */
  sensitive: boolean;
  value: string;
  onChange(v: string): void;
  submit: string;
  busy: boolean;
  error?: string;
  onSubmit(): void;
  /** More fields, below the first. */
  children?: ReactNode;
}) {
  return (
    <form
      className="flex w-full flex-col gap-2 2xl:gap-3"
      onSubmit={(e: FormEvent) => {
        e.preventDefault();
        props.onSubmit();
      }}
    >
      <label className="flex flex-col gap-1">
        <span className="text-sm font-semibold 2xl:text-md">{props.label}</span>
        <input
          autoFocus
          value={props.value}
          onChange={(e) => props.onChange(e.target.value)}
          className="h-[var(--control)] rounded-r1 border border-line bg-panel px-2 2xl:h-10 2xl:px-3 2xl:text-lg"
        />
      </label>
      {props.children}
      <p data-sensitive={props.sensitive || undefined} className={`text-sm 2xl:text-md ${props.error ? 'text-bad' : 'text-mute'}`}>{props.error ?? props.hint}</p>
      <Button variant="primary" type="submit" disabled={props.busy} className="self-start 2xl:h-10 2xl:px-4 2xl:text-md">
        {props.submit}
      </Button>
    </form>
  );
}
