import { MAX_OUTLINE, buildOutline, type Outline, type OutlineNode } from '../src/outline';

const flat = (nodes: OutlineNode[]): OutlineNode[] => nodes.flatMap((n) => [n, ...flat(n.c ?? [])]);

describe('the page outline', () => {
  afterEach(() => {
    document.body.innerHTML = '';
  });

  it('lists landmarks, headings, controls, fields and tables, never values', () => {
    document.body.innerHTML = `
      <nav aria-label="Workspace"><a href="/a">My issues</a><a href="/b">Settings</a></nav>
      <main>
        <h1>Kobber core / Issues</h1>
        <button data-testid="new-issue">New issue</button>
        <label for="q">Search</label><input id="q" type="search" value="mette@havnelab.dk">
        <p>Body text about <a href="/x">Anna's issue</a></p>
        <table><thead><tr><th>Key</th><th>Title</th></tr></thead><tbody><tr><td>A-1</td><td>Secret title</td></tr><tr><td>A-2</td><td>x</td></tr></tbody></table>
        <ul data-testid="rows"><li><button>Open</button> Row one</li><li>Row two</li><li>Row three</li></ul>
        <div data-sensitive data-testid="pupil"><h2>Anna Hansen</h2></div>
      </main>
      <div data-kupro-feedback><button>Feedback</button></div>`;
    const json = buildOutline(document.body, (el) => el.hasAttribute('data-kupro-feedback'));
    const outline = JSON.parse(json) as Outline;
    const nodes = flat(outline.tree);

    expect(nodes.find((n) => n.r === 'nav')).toMatchObject({ n: 'Workspace' });
    expect(nodes).toContainEqual(expect.objectContaining({ r: 'link', n: 'Settings' }));
    expect(nodes).toContainEqual(expect.objectContaining({ r: 'h1', n: 'Kobber core / Issues' }));
    expect(nodes).toContainEqual(expect.objectContaining({ r: 'button', id: 'new-issue', n: 'New issue' }));
    expect(nodes).toContainEqual(expect.objectContaining({ r: 'input[search]', n: 'Search' }));
    expect(nodes).toContainEqual(expect.objectContaining({ r: 'table', cols: ['Key', 'Title'], rows: 2 }));
    expect(nodes.find((n) => n.id === 'rows')).toMatchObject({ r: 'list', rows: 3, c: [{ r: 'button', n: 'Open' }] });
    expect(nodes.find((n) => n.id === 'pupil')).toEqual({ r: 'div', id: 'pupil', s: 1 });
    expect(json).not.toMatch(/mette|Anna|Secret|Body text|Row one|Feedback/);
  });

  it('takes column headers, not row headers, and leaves [data-sensitive] out of names', () => {
    document.body.innerHTML = `
      <table><thead><tr><th>Name</th><th>Grade</th></tr></thead>
        <tbody><tr><th scope="row">Mette Hansen</th><td>7</td></tr><tr><th>Anders Bo</th><td>4</td></tr></tbody></table>
      <table data-testid="bare"><tr><th>Pupil</th><th>Class</th></tr><tr><th>Anna Hansen</th><td>4B</td></tr></table>
      <h2>Report for <span data-sensitive>Anna Hansen</span></h2>
      <span id="who" data-sensitive>Anna Hansen</span><button aria-labelledby="who">x</button>`;
    const json = buildOutline(document.body, () => false);
    const nodes = flat((JSON.parse(json) as Outline).tree);
    expect(nodes.filter((n) => n.r === 'table').map((n) => n.cols)).toEqual([['Name', 'Grade'], ['Pupil', 'Class']]);
    expect(nodes).toContainEqual(expect.objectContaining({ r: 'h2', n: 'Report for' }));
    expect(json).not.toMatch(/Mette|Anders|Anna/);
  });

  it('checks the first list item before looking inside it', () => {
    document.body.innerHTML = `<ul data-testid="pupils"><li data-sensitive><button aria-label="Open Anna Hansen">Open</button></li><li>Two</li></ul>`;
    const json = buildOutline(document.body, () => false);
    expect(json).not.toContain('Anna');
    expect(flat((JSON.parse(json) as Outline).tree).find((n) => n.id === 'pupils')).toMatchObject({ rows: 2, c: [{ r: 'li', s: 1 }] });
  });

  it('outlines only what is marked data-sensitive="false" inside a sensitive page', () => {
    document.body.innerHTML = `<div data-sensitive><section><nav data-sensitive="false"><a href="/p">Pupils</a><h2 data-sensitive>Anna</h2></nav></section><h1>Anna Hansen</h1></div>`;
    const json = buildOutline(document.body, () => false);
    expect((JSON.parse(json) as Outline).tree).toEqual([{ r: 'div', s: 1, c: [{ r: 'nav', c: [{ r: 'link', n: 'Pupils' }, { r: 'h2', s: 1 }] }] }]);
    expect(json).not.toContain('Anna');
  });

  it('outlines nothing but the unmarked parts when the body itself is sensitive', () => {
    document.body.innerHTML = `<h1 aria-label="Anna Hansen">x</h1><input placeholder="Message Anna"><nav data-sensitive="false"><a href="/p">Pupils</a></nav>`;
    document.body.setAttribute('data-sensitive', '');
    try {
      const outline = JSON.parse(buildOutline(document.body, () => false)) as Outline;
      expect(outline.tree).toEqual([{ r: 'nav', c: [{ r: 'link', n: 'Pupils' }] }]);
    } finally {
      document.body.removeAttribute('data-sensitive');
    }
  });

  it('looks inside a display: contents wrapper', () => {
    const proto = HTMLElement.prototype as HTMLElement & { checkVisibility?: () => boolean };
    const before = proto.checkVisibility;
    // As browsers do: an element without a box of its own is not "visible".
    proto.checkVisibility = function (this: HTMLElement) {
      return getComputedStyle(this).display !== 'contents';
    };
    try {
      document.body.innerHTML = `<div style="display: contents"><main><h1>Classes</h1></main></div>`;
      const nodes = flat((JSON.parse(buildOutline(document.body, () => false)) as Outline).tree);
      expect(nodes).toContainEqual(expect.objectContaining({ r: 'h1', n: 'Classes' }));
    } finally {
      proto.checkVisibility = before;
    }
  });

  it('stays within the API limit on a huge page', () => {
    document.body.innerHTML = `<main>${'<section aria-label="Panel"><h2>A heading that is fairly long</h2><button>Do the thing</button></section>'.repeat(3000)}</main>`;
    expect(buildOutline(document.body, () => false).length).toBeLessThanOrEqual(MAX_OUTLINE);
  });
});
