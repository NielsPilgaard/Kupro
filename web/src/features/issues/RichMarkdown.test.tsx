import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import '../../i18n';
import { RichMarkdown } from './RichMarkdown';

describe('RichMarkdown', () => {
  it("collapses a feedback report's page outline instead of showing its markup", () => {
    const outline = '<details><summary>Page outline</summary>\n\n```json\n{"tree":[]}\n```\n\n</details>';
    const { container } = render(<RichMarkdown workspace="acme">{`It broke\n\n${outline}\n`}</RichMarkdown>);
    expect(screen.getByText('Page outline').tagName).toBe('SUMMARY');
    expect(container.querySelector('details')!.open).toBe(false);
    expect(container.querySelector('details code')!.textContent).toBe('{"tree":[]}\n');
    expect(container.textContent).not.toContain('<details>');
  });
});
