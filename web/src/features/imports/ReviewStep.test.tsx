import { cleanup, render, screen, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import { ReviewStep, type StepProps } from './steps';

const none = { count: 0, samples: [] };
const props = (plan: object) =>
  ({
    mapping: {},
    update: vi.fn(),
    go: vi.fn(),
    steps: ['projects', 'review'],
    decided: { fold: true, effort: true },
    description: { source: { kind: 'jira' }, projects: [] },
    plan: { create: none, reparented: none, effortByProject: [], ...plan },
  }) as unknown as StepProps;

describe('ReviewStep', () => {
  beforeEach(() => i18n.changeLanguage('en'));
  afterEach(cleanup);

  it('lists the milestones the import makes and says how many more there are (task 084)', () => {
    render(<ReviewStep {...props({ milestonesToCreate: 3, milestones: [{ project: 'WEB', name: '1.0', date: '2025-04-01' }] })} />);

    const row = within(screen.getByRole('table')).getAllByRole('row')[1]!;
    expect([...row.querySelectorAll('td')].map((c) => c.textContent)).toEqual(['1.0', 'WEB', 'Apr 1, 2025']);
    expect(screen.getByText('and 2 more')).toBeTruthy();
  });

  it('shows no milestone table when the import makes none', () => {
    render(<ReviewStep {...props({ milestonesToCreate: 0, milestones: [] })} />);

    expect(screen.queryByRole('table')).toBeNull();
  });
});
