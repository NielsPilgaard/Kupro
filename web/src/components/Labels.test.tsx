import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../i18n';
import { LabelPill, Labels } from './ui';

/** jsdom lays nothing out: a name longer than 10 characters counts as cut off. */
function fakeWidths() {
  vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockImplementation(function (this: HTMLElement) {
    return this.textContent && this.textContent.length > 10 ? 100 : 200;
  });
  vi.spyOn(HTMLElement.prototype, 'scrollWidth', 'get').mockReturnValue(150);
}

describe('labels', () => {
  beforeEach(async () => {
    await i18n.changeLanguage('en');
    fakeWidths();
  });
  afterEach(() => {
    cleanup();
    vi.restoreAllMocks();
  });

  it('shows a cut-off name in full on hover and focus, and only then is focusable', () => {
    render(<LabelPill name="customer-onboarding-flow" />);
    const pill = screen.getByText('customer-onboarding-flow').parentElement!;
    expect(pill.tabIndex).toBe(0);
    fireEvent.mouseEnter(pill);
    expect(screen.getByRole('tooltip').textContent).toBe('customer-onboarding-flow');
    fireEvent.mouseLeave(pill);
    expect(screen.queryByRole('tooltip')).toBeNull();
    fireEvent.focus(pill);
    expect(pill.getAttribute('aria-describedby')).toBe(screen.getByRole('tooltip').id);
    // The pointer leaving a focused pill keeps the name until focus goes too.
    fireEvent.mouseEnter(pill);
    fireEvent.mouseLeave(pill);
    expect(screen.getByRole('tooltip')).toBeTruthy();
    fireEvent.blur(pill);
    expect(screen.queryByRole('tooltip')).toBeNull();
  });

  it('gives a name that fits no tooltip and no tab stop', () => {
    render(<LabelPill name="ui" />);
    const pill = screen.getByText('ui').parentElement!;
    expect(pill.hasAttribute('tabindex')).toBe(false);
    fireEvent.mouseEnter(pill);
    expect(screen.queryByRole('tooltip')).toBeNull();
  });

  it('never cuts off a wrapping pill', () => {
    render(<LabelPill name="customer-onboarding-flow" wrap />);
    expect(screen.getByText('customer-onboarding-flow').parentElement!.hasAttribute('tabindex')).toBe(false);
  });

  it('names the hidden labels on hover of +N, and lists all of them on click without opening the row', () => {
    const openRow = vi.fn();
    render(
      <div onClick={openRow}>
        <Labels names={['ui', 'api', 'bug', 'docs']} />
      </div>,
    );
    const more = screen.getByRole('button', { name: '2 more labels' });
    fireEvent.mouseEnter(more);
    expect(screen.getByRole('tooltip').textContent).toBe('bug, docs');
    fireEvent.click(more);
    expect(openRow).not.toHaveBeenCalled();
    const list = screen.getByRole('dialog', { name: 'Labels' });
    expect([...list.querySelectorAll('.break-words')].map((e) => e.textContent)).toEqual(['ui', 'api', 'bug', 'docs']);
    expect(more.isConnected).toBe(true);
    expect(more.getAttribute('aria-expanded')).toBe('true');
    // Escape on the focused +N closes the list alone: it doesn't reach the page's shortcuts (the panel's Escape).
    const page = vi.fn();
    window.addEventListener('keydown', page);
    more.focus();
    fireEvent.keyDown(more, { key: 'Escape' });
    window.removeEventListener('keydown', page);
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(page).not.toHaveBeenCalled();
    expect(document.activeElement).toBe(more);
  });
});
