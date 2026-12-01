import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useParams } from '@tanstack/react-router';
import { useState, type FormEvent } from 'react';
import type { TFunction } from 'i18next';
import { useTranslation } from 'react-i18next';
import type { MemberResponse, WorkspaceRole } from '../../api/gen/types.gen';
import {
  deactivateMemberMutation,
  getWorkspaceOptions,
  getWorkspaceQueryKey,
  inviteMemberMutation,
  invitePlaceholderMutation,
  listMembersOptions,
  listMembersQueryKey,
  mergePlaceholderMutation,
  updateMemberMutation,
} from '../../api/gen/@tanstack/react-query.gen';
import { Topbar } from '../../app/AppShell';
import { Avatar, Button } from '../../components/ui';
import { useDate } from '../../lib/format';

const roles: WorkspaceRole[] = ['owner', 'member', 'guest'];
const inviteAction = 'invite';

/** Problem details the API answers member changes with (`code` plus the guest cap's numbers). */
type Problem = { code?: string; guests?: number; guestLimit?: number } | null;

/** `/w/:workspace/members`: who is in the workspace. Owners invite, change roles and billing access, and deactivate (task 018). */
export function MembersPage() {
  const { t } = useTranslation();
  const { workspace } = useParams({ strict: false }) as { workspace: string };
  const path = { workspace };
  const { data: info } = useQuery(getWorkspaceOptions({ path }));
  const { data: members } = useQuery(listMembersOptions({ path }));
  const isOwner = info?.role === 'owner';
  const people = members?.filter((m) => m.kind === 'human') ?? [];
  const active = people.filter((m) => m.status === 'active');
  const agents = members?.filter((m) => m.kind === 'agent' && m.status === 'active') ?? [];
  const invited = people.filter((m) => m.status === 'invited');
  const placeholders = people.filter((m) => m.status === 'placeholder');
  const deactivated = members?.filter((m) => m.status === 'deactivated') ?? [];
  // Only the latest action's error shows, so an old one doesn't linger after other changes succeed.
  const [lastAction, setLastAction] = useState<string | null>(null);
  const list = { workspace, isOwner, lastAction, onAction: setLastAction };

  return (
    <>
      <Topbar crumbs={[t('members.title')]} />
      <main className="mx-auto flex w-full max-w-3xl flex-col gap-8 overflow-auto p-6">
        {info && (
          <p className="flex gap-6 text-sm text-mute" data-testid="member-counts">
            <span>{t('members.seats', { count: info.seats })}</span>
            <span>
              {info.guestLimit == null
                ? t('members.guests', { count: info.guests })
                : t('members.guestsOfLimit', { count: info.guests, limit: info.guestLimit })}
            </span>
            <span>
              {info.agentLimit == null
                ? t('members.agentCount', { count: info.agents ?? 0 })
                : t('members.agentsOfLimit', { count: info.agents ?? 0, limit: info.agentLimit })}
            </span>
          </p>
        )}
        {isOwner && <InviteForm workspace={workspace} showError={lastAction === inviteAction} onAction={() => setLastAction(inviteAction)} />}
        <MemberList title={t('members.people')} members={active} {...list} />
        {agents.length > 0 && <MemberList title={t('members.agents')} members={agents} {...list} />}
        {isOwner && invited.length > 0 && <MemberList title={t('members.invited')} members={invited} {...list} />}
        {placeholders.length > 0 && (
          <section className="flex flex-col gap-2">
            <h2 className="text-lg font-semibold">{t('members.placeholders')}</h2>
            <p className="text-sm text-mute">{t('members.placeholdersHint')}</p>
            <ul className="flex flex-col">
              {placeholders.map((m) => (
                <PlaceholderRow key={m.id} member={m} targets={[...active, ...placeholders].filter((o) => o.id !== m.id)} {...list} />
              ))}
            </ul>
          </section>
        )}
        {isOwner && deactivated.length > 0 && <MemberList title={t('members.deactivated')} members={deactivated} {...list} />}
      </main>
    </>
  );
}

/** Refreshes the list and the counts after any change. */
function useRefresh(workspace: string) {
  const qc = useQueryClient();
  const path = { workspace };
  return () => {
    void qc.invalidateQueries({ queryKey: listMembersQueryKey({ path }) });
    void qc.invalidateQueries({ queryKey: getWorkspaceQueryKey({ path }) });
  };
}

function errorText(t: TFunction, error: Problem) {
  switch (error?.code) {
    case 'guest_limit_reached':
      return t('members.errors.guestLimit', { count: error.guests, limit: error.guestLimit });
    case 'already_member':
      return t('members.errors.alreadyMember');
    case 'last_owner':
      return t('members.errors.lastOwner');
    default:
      return t('members.errors.failed');
  }
}

function InviteForm({ workspace, showError, onAction }: { workspace: string; showError: boolean; onAction(): void }) {
  const { t } = useTranslation();
  const refresh = useRefresh(workspace);
  const [email, setEmail] = useState('');
  const [role, setRole] = useState<WorkspaceRole>('member');
  const [billing, setBilling] = useState(false);
  const invite = useMutation({
    ...inviteMemberMutation(),
    onSuccess: () => {
      setEmail('');
      setBilling(false);
    },
    onSettled: refresh,
  });

  return (
    <form
      className="flex flex-col gap-3 rounded-r2 border border-line p-4"
      onSubmit={(e: FormEvent) => {
        e.preventDefault();
        if (!email.trim()) return;
        onAction();
        invite.mutate({ path: { workspace }, body: { email: email.trim(), role, canManageBilling: billing } });
      }}
    >
      <h2 className="text-lg font-semibold">{t('members.invite')}</h2>
      <label className="flex flex-col gap-1">
        <span className="text-sm font-semibold">{t('members.email')}</span>
        <input
          type="email"
          required
          value={email}
          onChange={(e) => setEmail(e.target.value)}
          className="h-[var(--control)] rounded-r1 border border-line bg-panel px-2"
        />
      </label>
      <fieldset className="flex flex-col gap-1">
        <legend className="mb-1 text-sm font-semibold">{t('members.role')}</legend>
        {roles.map((r) => (
          <label key={r} className="flex cursor-pointer items-start gap-2 rounded-r1 px-2 py-1 hover:bg-sel">
            <input type="radio" name="role" value={r} checked={role === r} onChange={() => setRole(r)} className="mt-1" />
            <span className="flex flex-col">
              <span className="font-semibold">{t(`role.${r}`)}</span>
              <span className="text-sm text-mute">
                {t(`role.${r}Hint`)} {t(r === 'guest' ? 'members.noSeat' : 'members.takesSeat')}
              </span>
            </span>
          </label>
        ))}
      </fieldset>
      <label className="flex items-start gap-2 px-2">
        <input type="checkbox" checked={billing} onChange={(e) => setBilling(e.target.checked)} className="mt-1" />
        <span className="flex flex-col">
          <span className="font-semibold">{t('members.billing')}</span>
          <span className="text-sm text-mute">{t('members.billingHint')}</span>
        </span>
      </label>
      {showError && invite.isError && (
        <p role="alert" className="text-sm text-bad">
          {errorText(t, invite.error as Problem)}
        </p>
      )}
      <Button variant="primary" type="submit" disabled={invite.isPending || !email.trim()} className="self-start">
        {t('members.sendInvite')}
      </Button>
    </form>
  );
}

type RowProps = { workspace: string; isOwner: boolean; lastAction: string | null; onAction(id: string): void };

function MemberList({ title, members, ...row }: RowProps & { title: string; members: MemberResponse[] }) {
  return (
    <section className="flex flex-col gap-2">
      <h2 className="text-lg font-semibold">{title}</h2>
      <ul className="flex flex-col">
        {members.map((m) => (
          <MemberRow key={m.id} member={m} {...row} />
        ))}
      </ul>
    </section>
  );
}

function MemberRow({ member, workspace, isOwner, lastAction, onAction }: RowProps & { member: MemberResponse }) {
  const { t } = useTranslation();
  const date = useDate();
  const refresh = useRefresh(workspace);
  const [confirming, setConfirming] = useState(false);
  const update = useMutation({ ...updateMemberMutation(), onSettled: refresh });
  const deactivate = useMutation({ ...deactivateMemberMutation(), onSuccess: () => setConfirming(false), onSettled: refresh });
  const path = { workspace, memberId: member.id };
  const human = member.kind === 'human';
  const editable = isOwner && member.status !== 'deactivated';
  const error = lastAction === member.id ? ((update.error ?? deactivate.error) as Problem) : null;
  const change = (body: { role?: WorkspaceRole; canManageBilling?: boolean }) => {
    onAction(member.id);
    deactivate.reset();
    update.mutate({ path, body });
  };

  return (
    <li className="flex flex-col gap-1 border-b border-line py-2" data-testid="member-row">
      <div className="flex min-h-[var(--row)] flex-wrap items-center gap-3">
        <Avatar member={member} />
        <span className="flex min-w-0 flex-1 basis-48 flex-col">
          <span className="truncate font-semibold">{member.name}</span>
          <span className="truncate text-sm text-mute">
            {human
              ? member.email !== member.name
                ? member.email
                : null
              : t('palette.agentFor', { name: member.ownerName })}
            {member.joinedAt && member.status === 'active' && human && (
              <span> · {t('members.joined', { date: date(member.joinedAt) })}</span>
            )}
          </span>
        </span>
        {editable && human ? (
          <select
            value={member.role}
            aria-label={t('members.roleOf', { name: member.name })}
            onChange={(e) => change({ role: e.target.value as WorkspaceRole })}
            className="h-[var(--control)] rounded-r1 border border-line bg-panel px-2"
          >
            {roles.map((r) => (
              <option key={r} value={r} title={t(`role.${r}Hint`)}>
                {t(`role.${r}`)}
              </option>
            ))}
          </select>
        ) : (
          <span className="text-sm">{t(`role.${member.role}`)}</span>
        )}
        {human && <BillingCell member={member} editable={editable} onToggle={(on) => change({ canManageBilling: on })} />}
        {editable && (
          <Button variant="ghost" className="h-7 px-2 text-bad" onClick={() => setConfirming(true)}>
            {t('members.deactivate')}
          </Button>
        )}
      </div>
      {confirming && (
        <div role="alertdialog" aria-label={t('members.deactivateTitle', { name: member.name })} className="flex flex-wrap items-center gap-3 rounded-r1 bg-sel p-2 text-sm">
          <span className="flex-1">{t('members.deactivateConfirm', { name: member.name })}</span>
          <Button variant="ghost" onClick={() => setConfirming(false)}>
            {t('common.cancel')}
          </Button>
          <Button
            variant="primary"
            disabled={deactivate.isPending}
            onClick={() => {
              onAction(member.id);
              update.reset();
              deactivate.mutate({ path });
            }}
          >
            {t('members.deactivate')}
          </Button>
        </div>
      )}
      {error && (
        <p role="alert" className="text-sm text-bad">
          {errorText(t, error)}
        </p>
      )}
    </li>
  );
}

/** A person from an import. An owner invites them, and the same member joins, or merges them into someone already here (ADR-019). */
export function PlaceholderRow({ member, targets, workspace, isOwner, lastAction, onAction }: RowProps & { member: MemberResponse; targets: MemberResponse[] }) {
  const { t } = useTranslation();
  const refresh = useRefresh(workspace);
  const [open, setOpen] = useState<'invite' | 'merge' | null>(null);
  const [email, setEmail] = useState(member.email ?? '');
  const [role, setRole] = useState<WorkspaceRole>('member');
  const [into, setInto] = useState('');
  const invite = useMutation({ ...invitePlaceholderMutation(), onSettled: refresh });
  const merge = useMutation({ ...mergePlaceholderMutation(), onSettled: refresh });
  const path = { workspace, memberId: member.id };
  const failed = open === 'invite' ? invite.isError : merge.isError;
  const error = lastAction === member.id && failed ? ((open === 'invite' ? invite.error : merge.error) as Problem) : null;
  const control = 'h-[var(--control)] rounded-r1 border border-line bg-panel px-2';

  return (
    <li className="flex flex-col gap-1 border-b border-line py-2" data-testid="member-row">
      <div className="flex min-h-[var(--row)] flex-wrap items-center gap-3">
        <Avatar member={member} />
        <span className="flex min-w-0 flex-1 basis-48 flex-col">
          <span className="truncate font-semibold">{member.name}</span>
          {member.email && <span className="truncate text-sm text-mute">{member.email}</span>}
        </span>
        {isOwner && (
          <>
            <Button variant="ghost" className="h-7 px-2" onClick={() => setOpen('invite')}>
              {t('members.invitePlaceholder')}
            </Button>
            <Button variant="ghost" className="h-7 px-2" onClick={() => setOpen('merge')} disabled={targets.length === 0}>
              {t('members.mergeInto')}
            </Button>
          </>
        )}
      </div>
      {open === 'invite' && (
        <form
          className="flex flex-wrap items-end gap-3 rounded-r1 bg-sel p-2 text-sm"
          onSubmit={(e: FormEvent) => {
            e.preventDefault();
            onAction(member.id);
            invite.mutate({ path, body: { email: email.trim(), role } });
          }}
        >
          <label className="flex min-w-48 flex-1 flex-col gap-1">
            <span className="font-semibold">{t('members.email')}</span>
            <input type="email" required value={email} onChange={(e) => setEmail(e.target.value)} className={control} />
          </label>
          <label className="flex flex-col gap-1">
            <span className="font-semibold">{t('members.role')}</span>
            <select value={role} onChange={(e) => setRole(e.target.value as WorkspaceRole)} className={control}>
              {roles.map((r) => (
                <option key={r} value={r} title={t(`role.${r}Hint`)}>
                  {t(`role.${r}`)}
                </option>
              ))}
            </select>
          </label>
          <Button variant="ghost" onClick={() => setOpen(null)}>
            {t('common.cancel')}
          </Button>
          <Button variant="primary" type="submit" disabled={invite.isPending || !email.trim()}>
            {t('members.sendInvite')}
          </Button>
        </form>
      )}
      {open === 'merge' && (
        <div role="alertdialog" aria-label={t('members.mergeTarget', { name: member.name })} className="flex flex-col gap-2 rounded-r1 bg-sel p-2 text-sm">
          <span>{t('members.mergeConfirm', { name: member.name })}</span>
          <div className="flex flex-wrap items-center gap-3">
            <select
              value={into}
              aria-label={t('members.mergeTarget', { name: member.name })}
              onChange={(e) => setInto(e.target.value)}
              className={`${control} min-w-48 flex-1`}
            >
              <option value="" disabled>
                {t('members.mergeTarget', { name: member.name })}
              </option>
              {targets.map((o) => (
                <option key={o.id} value={o.id}>
                  {o.name}
                </option>
              ))}
            </select>
            <Button variant="ghost" onClick={() => setOpen(null)}>
              {t('common.cancel')}
            </Button>
            <Button
              variant="primary"
              disabled={merge.isPending || !into}
              onClick={() => {
                onAction(member.id);
                merge.mutate({ path, body: { intoMemberId: into } });
              }}
            >
              {t('members.merge')}
            </Button>
          </div>
        </div>
      )}
      {error && (
        <p role="alert" className="text-sm text-bad">
          {errorText(t, error)}
        </p>
      )}
    </li>
  );
}

/** Owners have billing access by role; for everyone else an Owner toggles it. */
function BillingCell({ member, editable, onToggle }: { member: MemberResponse; editable: boolean; onToggle(on: boolean): void }) {
  const { t } = useTranslation();
  if (member.role === 'owner') return <span className="w-32 text-sm text-mute">{t('members.billingAlways')}</span>;
  if (!editable) {
    return <span className="w-32 text-sm text-mute">{member.canManageBilling ? t('members.billing') : ''}</span>;
  }
  return (
    <label className="flex w-32 items-center gap-2 text-sm">
      <input type="checkbox" checked={member.canManageBilling} onChange={(e) => onToggle(e.target.checked)} />
      {t('members.billing')}
    </label>
  );
}
