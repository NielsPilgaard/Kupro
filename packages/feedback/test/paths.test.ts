import { pathPattern, requestPattern } from '../src/paths';

describe('route patterns', () => {
  it.each([
    ['/acme/issues/WEB-12', '/acme/issues/:key'],
    ['/acme/issues/123', '/acme/issues/:id'],
    ['/w/0193f2a4-7b1c-7d2e-9f00-112233445566/edit', '/w/:id/edit'],
    ['/files/9f86d081884c7d659a2feaa0', '/files/:id'],
    ['/u/01HZX3K9QW7VJ8C2N4B6M5T1RA', '/u/:id'],
    ['/people/mette%40havnelab.dk', '/people/:id'],
    ['/acme/settings/members', '/acme/settings/members'],
  ])('%s → %s', (path, pattern) => {
    expect(pathPattern(path)).toBe(pattern);
  });

  it('replaces a dotted token such as a JWT', () => {
    expect(pathPattern('/reset/eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.SflKxwRJSMeKKF2QT4fwpMeJf36POk6yJV_adQssw5c')).toBe('/reset/:id');
    expect(pathPattern('/files/report.final.pdf')).toBe('/files/report.final.pdf');
  });

  it('keeps query keys and drops their values', () => {
    expect(pathPattern('/acme/issues?q=mette%40havnelab.dk&sort=due&sort=key')).toBe('/acme/issues?q&sort');
  });

  it('treats a query key that is a token like a segment', () => {
    expect(pathPattern('/login/magic?k3Jd9fQx72LmPz0aBc')).toBe('/login/magic?:id');
  });

  it('logs a data: or blob: request by its type only', () => {
    expect(requestPattern('data:image/png;base64,iVBORw0KGgoAAAANSUhEUg', 'https://app.test')).toBe('data:image/png');
    expect(requestPattern('blob:https://app.test/0193f2a4-7b1c-7d2e-9f00-112233445566', 'https://app.test')).toBe('blob:');
  });

  it('drops a plain hash and keeps a hash route as a pattern', () => {
    expect(pathPattern('/page#top')).toBe('/page');
    expect(pathPattern('/#/classes/42?tab=x')).toBe('/#/classes/:id?tab');
  });

  it('names another site by host and its own requests by path', () => {
    expect(requestPattern('https://app.test/api/issues/7?x=1', 'https://app.test')).toBe('/api/issues/:id?x');
    expect(requestPattern('https://api.other.test/v1/users/42', 'https://app.test')).toBe('api.other.test/v1/users/:id');
  });
});
