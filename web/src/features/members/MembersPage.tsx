import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useParams } from '@tanstack/react-router';
import { Mail } from 'lucide-react';
import { useState, type FormEvent, type ReactNode } from 'react';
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
import { SettingsArea } from '../settings/SettingsArea';
import { Avatar, Button } from '../../components/ui';
import { useDate } from '../../lib/format';

const roles: WorkspaceRole[] = ['owner', 'member', 'guest'];
const inviteAction = 'invite';

/** Problem details the API answers member changes with (`code` plus the guest cap's numbers). */
type Problem = { code?: string; guests?: number; guestLimit?: number } | null;

/** `/w/:workspace/members`: who is in the workspace, in sections with clear columns (task 018; task 046 prototype 10). */
export function MembersPage() {
  const { t } = useTranslation();
  const { workspace } = useParams({ strict: false }) as { workspace: string };
  const path = { workspace };
  const { data: info } = useQuery(getWorkspaceOptions({ path }));
  const { data: members } = useQuery(listMembersOptions({ path }));
  const isOwner = info?.role === 'owner';
  const people = members?.filter((m) => m.kind === 'human') ?? [];
  const active = people.filter((m) => m.status === 'active');
  const seated = active.filter((m) => m.role !== 'guest');
  const guests = active.filter((m) => m.role === 'guest');
  const agents = members?.filter((m) => m.kind === 'agent' && m.status === 'active') ?? [];
  const invited = people.filter((m) => m.status === 'invited');
  const placeholders = people.filter((m) => m.status === 'placeholder');
  const deactivated = people.filter((m) => m.status === 'deactivated');
  const deactivatedAgents = members?.filter((m) => m.kind === 'agent' && m.status === 'deactivated') ?? [];
  // Only the latest action's error shows, so an old one doesn't linger after other changes succeed.
  const [lastAction, setLastAction] = useState<string | null>(null);
  const list = { workspace, isOwner, lastAction, onAction: setLastAction };
  const guestCount = info && (info.guestLimit == null ? String(info.guests) : t('members.ofLimit', { count: info.guests, limit: info.guestLimit }));
  const agentCount = info?.agentLimit == null ? String(agents.length) : t('members.ofLimit', { count: info.agents ?? 0, limit: info.agentLimit });

  return (
    <SettingsArea title={t('members.title')}>
      <main className="mx-auto flex w-full max-w-5xl min-w-0 flex-col gap-8 overflow-auto p-6 max-sm:p-4">
        {info && (
          <p className="flex flex-wrap items-center gap-x-6 gap-y-1 rounded-r2 border border-line bg-panel px-4 py-3" data-testid="member-counts">
            <span className="font-semibold">{t('members.seats', { count: info.seats })}</span>
            <span className="text-sm text-mute">
              {info.guestLimit == null
                ? t('members.guests', { count: info.guests })
                : t('members.guestsOfLimit', { count: info.guests, limit: info.guestLimit })}
            </span>
            <span className="text-sm text-mute">
              {info.agentLimit == null
                ? t('members.agentCount', { count: info.agents ?? 0 })
                : t('members.agentsOfLimit', { count: info.agents ?? 0, limit: info.agentLimit })}
            </span>
          </p>
        )}
        {isOwner && <InviteForm workspace={workspace} showError={lastAction === inviteAction} onAction={() => setLastAction(inviteAction)} />}
        <MemberTable title={t('members.people')} count={String(seated.length)} members={seated} {...list} />
        {isOwner && invited.length > 0 && <MemberTable title={t('members.invited')} count={String(invited.length)} members={invited} {...list} />}
        {guests.length > 0 && <MemberTable title={t('members.guestsTitle')} count={guestCount} members={guests} {...list} />}
        {agents.length > 0 && <MemberTable title={t('members.agents')} count={agentCount} members={agents} agents {...list} />}
        {placeholders.length > 0 && (
          <Section title={t('members.placeholders')} count={String(placeholders.length)} hint={t('members.placeholdersHint')}>
            <ul className="flex flex-col px-3 [&>li:last-child]:border-b-0">
              {placeholders.map((m) => (
                <PlaceholderRow key={m.id} member={m} targets={[...active, ...placeholders].filter((o) => o.id !== m.id)} {...list} />
              ))}
            </ul>
          </Section>
        )}
        {isOwner && deactivated.length > 0 && <MemberTable title={t('members.deactivated')} count={String(deactivated.length)} members={deactivated} {...list} />}
        {isOwner && deactivatedAgents.length > 0 && (
          <MemberTable title={t('members.deactivatedAgents')} count={String(deactivatedAgents.length)} members={deactivatedAgents} agents {...list} />
        )}
      </main>
    </SettingsArea>
  );
}

function Section({ title, count, hint, children }: { title: string; count?: string | null; hint?: string; children: ReactNode }) {
  return (
    <section className="flex flex-col gap-2">
      <h2 className="flex items-baseline gap-2 text-lg font-semibold">
        {title}
        {count && <span className="text-base font-normal text-mute">{count}</span>}
      </h2>
      {hint && <p className="-mt-1 text-sm text-mute">{hint}</p>}
      {/* Relative: an sr-only header cell would otherwise be placed against the page and widen it. */}
      <div className="relative overflow-x-auto rounded-r2 border border-line bg-panel">{children}</div>
    </section>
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
  const control = 'h-[var(--control)] rounded-r1 border border-line bg-panel px-2';

  return (
    <form
      className="flex flex-col gap-2"
      onSubmit={(e: FormEvent) => {
        e.preventDefault();
        if (!email.trim()) return;
        onAction();
        invite.mutate({ path: { workspace }, body: { email: email.trim(), role, canManageBilling: billing } });
      }}
    >
      <h2 className="text-lg font-semibold">{t('members.invite')}</h2>
      <div className="flex flex-wrap items-center gap-2">
        <input
          type="email"
          required
          value={email}
          aria-label={t('members.email')}
          placeholder={t('members.emailPlaceholder')}
          onChange={(e) => setEmail(e.target.value)}
          className={`${control} min-w-60 flex-1 px-2.5`}
        />
        <select aria-label={t('members.role')} value={role} onChange={(e) => setRole(e.target.value as WorkspaceRole)} className={control}>
          {roles.map((r) => (
            <option key={r} value={r}>
              {t(`role.${r}`)}
            </option>
          ))}
        </select>
        <label className="flex h-[var(--control)] items-center gap-2 px-1" title={t('members.billingHint')}>
          <input type="checkbox" checked={billing} onChange={(e) => setBilling(e.target.checked)} />
          {t('members.billing')}
        </label>
        <Button variant="primary" type="submit" disabled={invite.isPending || !email.trim()}>
          <Mail size={16} strokeWidth={1.5} aria-hidden="true" />
          {t('members.sendInvite')}
        </Button>
      </div>
      <p className="text-sm text-mute">
        {t(`role.${role}Hint`)} {t(role === 'guest' ? 'members.noSeat' : 'members.takesSeat')}
        {billing && ` ${t('members.billingHint')}`}
      </p>
      {showError && invite.isError && (
        <p role="alert" className="text-sm text-bad">
          {errorText(t, invite.error as Problem)}
        </p>
      )}
    </form>
  );
}

type RowProps = { workspace: string; isOwner: boolean; lastAction: string | null; onAction(id: string): void };

const th = 'h-[var(--row)] border-b border-line px-3 text-left text-sm font-semibold whitespace-nowrap text-mute';
const td = 'h-[var(--row)] px-3 whitespace-nowrap';

function MemberTable({ title, count, members, agents = false, ...row }: RowProps & { title: string; count?: string | null; members: MemberResponse[]; agents?: boolean }) {
  const { t } = useTranslation();
  return (
    <Section title={title} count={count}>
      <table className="w-full border-collapse">
        <thead>
          <tr>
            <th className={th}>{t(agents ? 'members.col.agent' : 'members.col.name')}</th>
            {agents ? (
              <th className={th}>{t('members.col.actsFor')}</th>
            ) : (
              <>
                <th className={`${th} max-sm:hidden`}>{t('members.email')}</th>
                <th className={th}>{t('members.role')}</th>
                <th className={th}>{t('members.col.seat')}</th>
                <th className={th}>{t('members.billing')}</th>
                <th className={`${th} max-md:hidden`}>{t('members.col.joined')}</th>
              </>
            )}
            <th className={th}>
              <span className="sr-only">{t('members.col.actions')}</span>
            </th>
          </tr>
        </thead>
        {members.map((m) => (
          <MemberRow key={m.id} member={m} columns={agents ? 3 : 7} {...row} />
        ))}
      </table>
    </Section>
  );
}

/** One `<tbody>` per member, so the confirm and an error sit in rows of their own under it. */
function MemberRow({ member, columns, workspace, isOwner, lastAction, onAction }: RowProps & { member: MemberResponse; columns: number }) {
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
  const email = human && member.email && member.email !== member.name ? member.email : null;

  return (
    <tbody data-testid="member-row" className="border-b border-line last:border-b-0 hover:bg-sel/50">
      <tr>
        <td className={td}>
          <span className="flex min-w-0 items-center gap-2.5">
            <Avatar member={member} />
            <span className="flex min-w-0 flex-col">
              <span data-sensitive className={`truncate font-semibold ${human ? '' : 'font-mono'}`}>{member.name}</span>
              {email && <span data-sensitive className="truncate text-sm text-mute sm:hidden">{email}</span>}
            </span>
          </span>
        </td>
        {human ? (
          <>
            <td data-sensitive className={`${td} text-mute max-sm:hidden`}>{email}</td>
            <td className={td}>
              {editable ? (
                <select
                  value={member.role}
                  data-sensitive
                  aria-label={t('members.roleOf', { name: member.name })}
                  onChange={(e) => change({ role: e.target.value as WorkspaceRole })}
                  className="h-[calc(var(--control)-4px)] rounded-r1 border border-line bg-panel px-1.5"
                >
                  {roles.map((r) => (
                    <option key={r} value={r} title={t(`role.${r}Hint`)}>
                      {t(`role.${r}`)}
                    </option>
                  ))}
                </select>
              ) : (
                t(`role.${member.role}`)
              )}
            </td>
            <td className={td}>{member.status !== 'deactivated' && <SeatPill member={member} />}</td>
            <td className={td}>
              <BillingCell member={member} editable={editable} onToggle={(on) => change({ canManageBilling: on })} />
            </td>
            <td className={`${td} text-mute max-md:hidden`}>{member.joinedAt && member.status === 'active' ? date(member.joinedAt) : ''}</td>
          </>
        ) : (
          <td data-sensitive className={td}>{member.ownerName}</td>
        )}
        <td className={`${td} text-right`}>
          {editable && (
            <Button variant="ghost" className="h-7 px-2 text-bad" onClick={() => setConfirming(true)}>
              {t('members.deactivate')}
            </Button>
          )}
        </td>
      </tr>
      {confirming && (
        <tr>
          <td colSpan={columns} className="px-3 pb-2">
            <div role="alertdialog" data-sensitive aria-label={t('members.deactivateTitle', { name: member.name })} className="flex flex-wrap items-center gap-3 rounded-r1 bg-sel p-2 text-sm">
              <span className="min-w-48 flex-1">{t('members.deactivateConfirm', { name: member.name })}</span>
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
          </td>
        </tr>
      )}
      {error && (
        <tr>
          <td colSpan={columns} className="px-3 pb-2">
            <p role="alert" className="text-sm whitespace-normal text-bad">
              {errorText(t, error)}
            </p>
          </td>
        </tr>
      )}
    </tbody>
  );
}

/** Owners and Members take a seat; Guests are free (ADR-013). */
function SeatPill({ member }: { member: MemberResponse }) {
  const { t } = useTranslation();
  const seat = member.role !== 'guest';
  return (
    <span className={`inline-flex h-6 items-center rounded-full px-2 text-sm ${seat ? 'bg-acc/15 text-acc-ink' : 'bg-sunk text-mute'}`}>
      {t(seat ? 'members.seat' : 'members.free')}
    </span>
  );
}

/** A person from an import. An owner invites them, and the same member joins, or merges them into someone already here (ADR-019). */
export function PlaceholderRow({
  member,
  targets,
  workspace,
  isOwner,
  lastAction,
  onAction,
  onChange,
}: RowProps & { member: MemberResponse; targets: MemberResponse[]; /** After an invite or merge, for views that show more than members. */ onChange?(): void }) {
  const { t } = useTranslation();
  const refreshMembers = useRefresh(workspace);
  const refresh = () => (refreshMembers(), onChange?.());
  const [open, setOpen] = useState<'invite' | 'merge' | null>(null);
  const [email, setEmail] = useState(member.email ?? '');
  const [role, setRole] = useState<WorkspaceRole>('member');
  const [billing, setBilling] = useState(false);
  const [into, setInto] = useState('');
  const invite = useMutation({ ...invitePlaceholderMutation(), onSuccess: () => toggle(null), onSettled: refresh });
  const merge = useMutation({ ...mergePlaceholderMutation(), onSettled: refresh });
  const path = { workspace, memberId: member.id };
  // Each opening starts from the defaults, so billing access is never granted by a tick left from before.
  const toggle = (next: 'invite' | 'merge' | null) => {
    setOpen(next);
    setRole('member');
    setBilling(false);
  };
  const failed = open === 'invite' ? invite.isError : merge.isError;
  const error = lastAction === member.id && failed ? ((open === 'invite' ? invite.error : merge.error) as Problem) : null;
  const control = 'h-[var(--control)] rounded-r1 border border-line bg-panel px-2';

  return (
    <li className="flex flex-col gap-1 border-b border-line py-2" data-testid="member-row">
      <div className="flex min-h-[var(--row)] flex-wrap items-center gap-3">
        <Avatar member={member} />
        <span className="flex min-w-0 flex-1 basis-48 flex-col">
          <span data-sensitive className="truncate font-semibold">{member.name}</span>
          {member.email && <span data-sensitive className="truncate text-sm text-mute">{member.email}</span>}
        </span>
        {isOwner && (
          <>
            <Button variant="ghost" className="h-7 px-2" onClick={() => toggle('invite')}>
              {t('members.invitePlaceholder')}
            </Button>
            <Button variant="ghost" className="h-7 px-2" onClick={() => toggle('merge')} disabled={targets.length === 0}>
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
            invite.mutate({ path, body: { email: email.trim(), role, canManageBilling: billing } });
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
          {/* As on the main invite form: billing access is granted when inviting (task 061 Q2). */}
          <label className="flex h-[var(--control)] items-center gap-2 px-1" title={t('members.billingHint')}>
            <input type="checkbox" checked={billing} onChange={(e) => setBilling(e.target.checked)} />
            {t('members.billing')}
          </label>
          <Button variant="ghost" onClick={() => toggle(null)}>
            {t('common.cancel')}
          </Button>
          <Button variant="primary" type="submit" disabled={invite.isPending || !email.trim()}>
            {t('members.sendInvite')}
          </Button>
        </form>
      )}
      {open === 'merge' && (
        <div role="alertdialog" data-sensitive aria-label={t('members.mergeTarget', { name: member.name })} className="flex flex-col gap-2 rounded-r1 bg-sel p-2 text-sm">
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
            <Button variant="ghost" onClick={() => toggle(null)}>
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
  if (member.role === 'owner') return <span className="text-sm text-mute">{t('members.billingOwner')}</span>;
  if (!editable) return <span className="text-sm text-mute">{member.canManageBilling ? t('members.billingYes') : ''}</span>;
  return <input type="checkbox" checked={member.canManageBilling} onChange={(e) => onToggle(e.target.checked)} aria-label={t('members.billing')} />;
}
