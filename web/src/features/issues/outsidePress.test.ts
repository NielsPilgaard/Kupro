import { afterEach, describe, expect, it } from 'vitest';
import { closesPanel } from './outsidePress';

/** The shell's shape: a page column beside the panel, and overlays outside both. */
function shell(page: string, panel = '<textarea></textarea>', outside = '') {
  document.body.innerHTML = `<div data-page>${page}</div><aside id="panel">${panel}</aside>${outside}`;
  return document.getElementById('panel')!;
}
const at = (selector: string) => document.querySelector(selector);

describe('closesPanel', () => {
  afterEach(() => (document.body.innerHTML = ''));

  it('closes on a press on the page outside the panel', () => {
    const panel = shell('<main><p id="t">text</p></main>');
    expect(closesPanel(at('#t'), panel)).toBe(true);
  });

  it('stays open for a press inside the panel', () => {
    const panel = shell('', '<button id="t">x</button>');
    expect(closesPanel(at('#t'), panel)).toBe(false);
  });

  it('leaves a press on another row or card to switch the issue', () => {
    const panel = shell('<div data-key="KUP-2"><span id="t">Title</span></div><a id="l" href="/w/a?issue=KUP-3">KUP-3</a>');
    expect(closesPanel(at('#t'), panel)).toBe(false);
    expect(closesPanel(at('#l'), panel)).toBe(false);
  });

  it.each([
    ['a dialog', '<div role="dialog"><button id="t">ok</button></div>'],
    ['a native dialog', '<dialog open><input id="t"></dialog>'],
    ['a picker trigger', '<button aria-haspopup="listbox" id="t">Status</button>'],
    ['a picker list', '<div cmdk-root><div id="t">Done</div></div>'],
    ['a menu', '<div role="menu"><div id="t">item</div></div>'],
    ['a toast', '<div role="status"><button id="t">Undo</button></div>'],
    ['a marked popover', '<form data-keep-panel><input id="t"></form>'],
  ])('stays open for a press in %s on the page', (_, html) => {
    const panel = shell(html);
    expect(closesPanel(at('#t'), panel)).toBe(false);
  });

  it('stays open for a press outside the page column: sidebar, palette, voice card', () => {
    const panel = shell('', undefined, '<nav><button id="t">Collapse</button></nav>');
    expect(closesPanel(at('#t'), panel)).toBe(false);
  });

  it('stays open while a popover in the panel is open', () => {
    const panel = shell('<p id="t">text</p>', '<button aria-haspopup="listbox" aria-expanded="true">Labels</button>');
    expect(closesPanel(at('#t'), panel)).toBe(false);
  });

  it('stays open while a suggestion list in the panel is open', () => {
    const panel = shell('<p id="t">text</p>', '<input role="combobox" aria-expanded="true">');
    expect(closesPanel(at('#t'), panel)).toBe(false);
  });

  it('stays open while the panel holds unsaved text', () => {
    const panel = shell('<p id="t">text</p>', '<textarea data-unsaved>draft</textarea>');
    expect(closesPanel(at('#t'), panel)).toBe(false);
  });
});
