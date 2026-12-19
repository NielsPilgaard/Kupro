import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { client } from '../../api/client';
import type { MemberResponse } from '../../api/gen/types.gen';
import i18n from '../../i18n';
import { PeopleTab } from './ImportsPage';

const member = (id: string, name: string, status: MemberResponse['status']): MemberResponse => ({
  id,
  kind: 'human',
  name,
  email: `${id}@acme.example`,
  role: 'member',
  canManageBilling: false,
  status,
  ownerName: null,
  joinedAt: null,
});

const members = [
  member('m1', 'Ada Matched', 'active'),
  member('m2', 'Bo Invited', 'invited'),
  member('m3', 'Cy Placeholder', 'placeholder'),
  member('m4', 'Not From This Import', 'placeholder'),
];

describe('PeopleTab', () => {
  let writes: { url: string; body: unknown }[];

  beforeEach(async () => {
    await i18n.changeLanguage('en');
    writes = [];
    client.setConfig({
      baseUrl: 'http://test',
      fetch: async (input: RequestInfo | URL) => {
        const request = input as Request;
        if (request.method !== 'GET') {
          writes.push({ url: new URL(request.url).pathname, body: await request.clone().json() });
          return Response.json(members[2]);
        }
        return Response.json(members);
      },
    });
  });
  afterEach(cleanup);

  const onChange = vi.fn();

  function show() {
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <PeopleTab
          workspace="acme"
          people={[
            { sourceId: 'u1', memberId: 'm1', outcome: 'matched' },
            { sourceId: 'u1b', memberId: 'm1', outcome: 'matched' },
            { sourceId: 'u2', memberId: 'm2', outcome: 'invited' },
            { sourceId: 'u3', memberId: 'm3', outcome: 'placeholder' },
          ]}
          onChange={onChange}
        />
      </QueryClientProvider>,
    );
  }

  it('lists everyone the import brought in, grouped, and only them', async () => {
    show();
    const matched = await screen.findByRole('region', { name: 'Matched to a member' });
    expect(within(matched).getAllByText('Ada Matched')).toHaveLength(1);
    expect(within(screen.getByRole('region', { name: 'Invited' })).getByText('Bo Invited')).toBeTruthy();
    expect(within(screen.getByRole('region', { name: 'Placeholders' })).getByText('Cy Placeholder')).toBeTruthy();
    expect(screen.queryByText('Not From This Import')).toBeNull();
  });

  it('invites a placeholder with billing access, then refreshes the import', async () => {
    onChange.mockClear();
    show();
    const placeholders = await screen.findByRole('region', { name: 'Placeholders' });
    fireEvent.click(within(placeholders).getByRole('button', { name: 'Invite' }));
    fireEvent.click(within(placeholders).getByRole('checkbox', { name: 'Billing access' }));
    fireEvent.click(within(placeholders).getByRole('button', { name: 'Send invite' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]).toEqual({ url: '/api/v1/workspaces/acme/members/m3/invite', body: { email: 'm3@acme.example', role: 'member', canManageBilling: true } });
    // The person moves from Placeholders to Invited: the import's people list is read again.
    await waitFor(() => expect(onChange).toHaveBeenCalled());
  });

  it('starts every invite form without billing access, also after a cancelled tick', async () => {
    show();
    const placeholders = await screen.findByRole('region', { name: 'Placeholders' });
    fireEvent.click(within(placeholders).getByRole('button', { name: 'Invite' }));
    fireEvent.click(within(placeholders).getByRole('checkbox', { name: 'Billing access' }));
    fireEvent.click(within(placeholders).getByRole('button', { name: 'Cancel' }));
    fireEvent.click(within(placeholders).getByRole('button', { name: 'Invite' }));
    expect(within(placeholders).getByRole<HTMLInputElement>('checkbox', { name: 'Billing access' }).checked).toBe(false);
  });

  it('says so when the import brought nobody in', async () => {
    render(
      <QueryClientProvider client={new QueryClient()}>
        <PeopleTab workspace="acme" people={[]} />
      </QueryClientProvider>,
    );
    expect(await screen.findByText("This import hasn't brought anyone in yet.")).toBeTruthy();
  });
});
