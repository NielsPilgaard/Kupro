import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { client } from '../../api/client';
import type { ImportResponse } from '../../api/gen/types.gen';
import i18n from '../../i18n';
import { DeleteImport } from './EndImport';

const draft = { id: 'i1', sourceKind: 'csv', state: 'active', committed: false, deletable: true } as ImportResponse;

describe('DeleteImport', () => {
  let deletes: string[];
  let status: number;

  beforeEach(async () => {
    await i18n.changeLanguage('en');
    deletes = [];
    status = 204;
    client.setConfig({
      baseUrl: 'http://test',
      fetch: async (input: RequestInfo | URL) => {
        const request = input as Request;
        if (request.method === 'DELETE') deletes.push(new URL(request.url).pathname);
        return status === 204 ? new Response(null, { status }) : Response.json({ title: 'import_has_records' }, { status });
      },
    });
  });
  afterEach(cleanup);

  function show(onDeleted = vi.fn()) {
    render(
      <QueryClientProvider client={new QueryClient()}>
        <DeleteImport workspace="acme" imp={draft} icon onDeleted={onDeleted} />
      </QueryClientProvider>,
    );
    fireEvent.click(screen.getByRole('button', { name: /^Delete import:/ }));
    return onDeleted;
  }

  it('deletes only after the owner confirms', async () => {
    const onDeleted = show();
    const dialog = screen.getByRole('dialog');
    expect(deletes).toEqual([]);

    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete import' }));

    await waitFor(() => expect(onDeleted).toHaveBeenCalled());
    expect(deletes).toEqual(['/api/v1/workspaces/acme/imports/i1']);
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  it('cancels without deleting', () => {
    show();
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(deletes).toEqual([]);
  });

  it('stays open and says so when the server refuses', async () => {
    status = 409;
    const onDeleted = show();
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Delete import' }));
    expect(await screen.findByRole('alert')).toBeTruthy();
    expect(onDeleted).not.toHaveBeenCalled();
  });
});
