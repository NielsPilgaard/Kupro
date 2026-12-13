import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { client } from '../../api/client';
import type { PlanBudget } from '../../api/gen/types.gen';
import { ToastProvider } from '../../components/Toasts';
import i18n from '../../i18n';
import { budgetError, parseHours, shareOf } from './budget';
import { BudgetEditor } from './BudgetEditor';

const atlas: PlanBudget = { hours: 11000, from: '2027-01-01', to: '2031-12-31', plannedHours: 7940, paceHours: 3205, loggedHours: null };

/** Renders the editor against a fake API and returns what it wrote. */
function show(budget: PlanBudget | null, role = 'member') {
  const writes: { method: string; body: unknown }[] = [];
  client.setConfig({
    baseUrl: 'http://test',
    fetch: async (input: RequestInfo | URL) => {
      const request = input as Request;
      if (request.method === 'GET') return Response.json({ role });
      const text = await request.text();
      writes.push({ method: request.method, body: text ? JSON.parse(text) : null });
      return text ? Response.json(JSON.parse(text)) : new Response(null, { status: 204 });
    },
  });
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <ToastProvider>
        <BudgetEditor workspace="acme" projectKey="ATL" budget={budget} />
      </ToastProvider>
    </QueryClientProvider>,
  );
  return writes;
}

beforeEach(() => i18n.changeLanguage('en'));
afterEach(cleanup);

describe('hour budget', () => {
  it('reads hours as people write them in both languages', () => {
    expect(['11000', '11.000', '11,000', '11 000', '1.250.000', '12,5', '12.5'].map(parseHours)).toEqual([11000, 11000, 11000, 11000, 1250000, 12.5, 12.5]);
    expect(['', '0', '-5', 'many', '1e5'].map(parseHours)).toEqual([null, null, null, null, null]);
  });

  it('needs both days in order, or neither', () => {
    expect(budgetError(10, '', '')).toBeNull();
    expect(budgetError(10, '2027-01-01', '')).toBe('budgetDatesBoth');
    expect(budgetError(10, '2027-02-01', '2027-01-01')).toBe('budgetDatesOrder');
    expect(budgetError(10, '2027-01-01', '2027-01-01')).toBeNull();
    expect(shareOf(1950, 1800)).toBe(100);
  });

  it('sets a budget without a period', async () => {
    const writes = show(null);
    fireEvent.click(await screen.findByRole('button', { name: 'Set hour budget' }));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(screen.getByRole('alert').textContent).toBe('Write the hours as a number above 0.');
    fireEvent.change(screen.getByLabelText('Hour budget'), { target: { value: '11.000' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(writes).toEqual([{ method: 'PUT', body: { hours: 11000, from: null, to: null } }]));
    await waitFor(() => expect(screen.queryByRole('form')).toBeNull());
  });

  it('shows its use and removes it', async () => {
    const writes = show(atlas);
    fireEvent.click(await screen.findByRole('button', { name: '7,940 of 11,000h planned' }));
    expect(screen.queryByText(/logged/)).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Remove budget' }));
    await waitFor(() => expect(writes).toEqual([{ method: 'DELETE', body: null }]));
  });

  it('shows logged hours when the API sends them, and how far over the plan is', async () => {
    show({ ...atlas, hours: 1800, plannedHours: 1950, loggedHours: 610.5 }, 'owner');
    expect(await screen.findByRole('button', { name: '1,950 of 1,800h planned, 150h over' })).toBeTruthy();
    expect(screen.getByText(/610.5h logged · to 31 Dec 2031|610.5h logged · to Dec 31, 2031/)).toBeTruthy();
  });

  it('gives guests nothing to edit', async () => {
    show(atlas, 'guest');
    expect(await screen.findByText('7,940 of 11,000h planned')).toBeTruthy();
    expect(screen.queryByRole('button')).toBeNull();
  });
});
