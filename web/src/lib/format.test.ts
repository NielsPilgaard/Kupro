import { describe, expect, it } from 'vitest';
import { cleanKey, freeKeyOf, keyOf, slugOf } from './format';

describe('names to ids', () => {
  it('keeps Danish letters readable in workspace slugs', () => {
    expect(slugOf('Æblegården ApS')).toBe('aeblegaarden-aps');
    expect(slugOf('  Café Øst!  ')).toBe('cafe-oest');
  });

  it('keeps Danish letters readable in project keys', () => {
    expect(keyOf('Ærø Webshop')).toBe('AERO');
    expect(keyOf('2026 Roadmap')).toBe('ROAD');
  });

  it('proposes a project key nobody uses yet', () => {
    expect(freeKeyOf('Kupro', [])).toBe('KUPR');
    expect(freeKeyOf('Kupro Feedback', ['KUPR'])).toBe('KUPF');
    expect(freeKeyOf('Kupro Feedback', ['KUPR', 'KUPF'])).toBe('KUPR2');
    expect(freeKeyOf('Kupro', ['KUPR', 'KUPR2'])).toBe('KUPR3');
  });

  it('cleans a typed project key', () => {
    expect(cleanKey('kup-fb 1')).toBe('KUPFB1');
    expect(cleanKey('1abc')).toBe('ABC');
  });
});
