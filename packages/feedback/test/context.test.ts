import { collectContext, parseUserAgent } from '../src/context';

describe('the browser context', () => {
  it.each([
    [
      'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0.0.0 Safari/537.36',
      { browser: 'Chrome 141', os: 'Windows 10/11' },
    ],
    [
      'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0.0.0 Safari/537.36 Edg/141.0.0.0',
      { browser: 'Edge 141', os: 'Windows 10/11' },
    ],
    [
      'Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.2 Safari/605.1.15',
      { browser: 'Safari 18.2', os: 'macOS' },
    ],
    [
      'Mozilla/5.0 (iPhone; CPU iPhone OS 18_1 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.1 Mobile/15E148 Safari/604.1',
      { browser: 'Safari 18.1', os: 'iOS 18.1' },
    ],
    ['Mozilla/5.0 (X11; Linux x86_64; rv:133.0) Gecko/20100101 Firefox/133.0', { browser: 'Firefox 133', os: 'Linux' }],
    [
      'Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0.0.0 Mobile Safari/537.36',
      { browser: 'Chrome 141', os: 'Android 14' },
    ],
  ])('%s', (ua, expected) => {
    expect(parseUserAgent(ua)).toEqual(expected);
  });

  it('splits the host context into the app version and the rest', () => {
    const context = collectContext('/:slug/classes/:id', { appVersion: '2026.12.18', role: 'teacher', plan: undefined, seats: 30 });
    expect(context).toMatchObject({ route: '/:slug/classes/:id', appVersion: '2026.12.18', extra: { role: 'teacher', seats: '30' } });
    expect(context.viewportWidth).toBeGreaterThan(0);
  });

  it('keeps extras within the intake limits', () => {
    const context = collectContext('/', { ['k'.repeat(50)]: 'v'.repeat(300), ' ': 'blank name' });
    expect(context.extra).toEqual({ ['k'.repeat(40)]: 'v'.repeat(200) });
  });

  it('takes any host value without throwing', () => {
    const cycle: Record<string, unknown> = {};
    cycle.self = cycle;
    const context = collectContext('/', { track: () => {}, big: BigInt(7), cycle, sym: Symbol('s') });
    expect(context.extra).toMatchObject({ big: '7', sym: 'Symbol(s)' });
    expect(typeof context.extra!.track).toBe('string');
  });
});
