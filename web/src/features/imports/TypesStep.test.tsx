import { cleanup, render, screen, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import { TypesStep, type StepProps } from './steps';

describe('TypesStep', () => {
  beforeEach(() => i18n.changeLanguage('en'));
  afterEach(cleanup);

  it('folds types the source has no items of away below the used ones (task 061 B2)', () => {
    const props = {
      mapping: { scope: { skipTypes: ['p2/Issue'] } },
      update: vi.fn(),
      description: {
        source: { kind: 'azureDevOps' },
        itemTypes: [
          { id: 'p1/Bug', name: 'Bug', inUse: true },
          { id: 'p1/Issue', name: 'Issue', inUse: true },
          { id: 'p2/Issue', name: 'Issue', inUse: false },
          { id: 'p2/Risk', name: 'Risk', inUse: false },
          { id: 'p3/Story', name: 'Story' },
        ],
      },
    } as unknown as StepProps;
    const { container } = render(<TypesStep {...props} />);

    // An Issue used in one process and not in another is two rows: one row would show only the first one's skip.
    const folded = container.querySelector('details')!;
    expect(within(folded).getByText('2 types with no items in the source')).toBeTruthy();
    expect(within(folded).getAllByRole('row').map((r) => r.querySelector('td')?.textContent)).toEqual([undefined, 'Issue', 'Risk']);
    expect(within(folded).getByRole('combobox', { name: /Issue/ })).toHaveProperty('value', 'skip');
    const shown = [...container.querySelectorAll('table')][0]!;
    expect(within(shown).getAllByRole('row').map((r) => r.querySelector('td')?.textContent)).toEqual([undefined, 'Bug', 'Issue', 'Story']);
    expect(within(shown).getByRole('combobox', { name: /Issue/ })).toHaveProperty('value', 'task');
    expect(screen.getAllByRole('combobox')).toHaveLength(5);
  });
});
