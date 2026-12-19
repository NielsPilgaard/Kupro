import { embedOptions } from '../src/embedOptions';

function tag(src: string, key?: string): HTMLScriptElement {
  const script = document.createElement('script');
  script.src = src;
  if (key !== undefined) script.dataset.key = key;
  return script;
}

describe('embed.js', () => {
  it('loads the widget from beside itself and posts to the same Kupro', () => {
    expect(embedOptions(tag('https://app.kupro.dk/feedback/embed.js', ' kfb_pub_abc '), 'da-DK')).toEqual({
      module: 'https://app.kupro.dk/feedback/feedback.js',
      options: { endpoint: 'https://app.kupro.dk/api/v1/feedback', key: 'kfb_pub_abc', locale: 'da-DK' },
    });
  });

  it('leaves the language to the browser when the page has none', () => {
    expect(embedOptions(tag('https://app.kupro.dk/feedback/embed.js', 'kfb_pub_abc'), '')?.options.locale).toBeUndefined();
  });

  it('does nothing without a key or outside a script tag', () => {
    expect(embedOptions(tag('https://app.kupro.dk/feedback/embed.js'), 'en')).toBeNull();
    expect(embedOptions(tag('https://app.kupro.dk/feedback/embed.js', ''), 'en')).toBeNull();
    expect(embedOptions(null, 'en')).toBeNull();
    expect(embedOptions(document.createElement('div'), 'en')).toBeNull();
  });
});
