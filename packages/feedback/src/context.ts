// Browser, screen and page (task 047 §1). Field limits follow the API's FeedbackContext.

export interface FeedbackContext {
  browser?: string;
  os?: string;
  viewportWidth?: number;
  viewportHeight?: number;
  pixelRatio?: number;
  colorScheme?: 'light' | 'dark';
  locale?: string;
  timeZone?: string;
  route?: string;
  appVersion?: string;
  extra?: Record<string, string>;
}

/** Browser and OS with versions from a user agent string: "Chrome 141", "Windows 10/11". */
export function parseUserAgent(ua: string): { browser?: string; os?: string } {
  const browser =
    match(ua, /Edg(?:A|iOS)?\/(\d+)/, 'Edge') ??
    match(ua, /OPR\/(\d+)/, 'Opera') ??
    match(ua, /SamsungBrowser\/(\d+)/, 'Samsung Internet') ??
    match(ua, /(?:Firefox|FxiOS)\/(\d+)/, 'Firefox') ??
    match(ua, /(?:Chrome|CriOS)\/(\d+)/, 'Chrome') ??
    (/Safari\//.test(ua) ? match(ua, /Version\/(\d+(?:\.\d+)?)/, 'Safari') : undefined);

  let os: string | undefined;
  const ios = /(?:iPhone|iPad|iPod).*? OS (\d+)(?:_(\d+))?/.exec(ua);
  const android = /Android (\d+(?:\.\d+)?)/.exec(ua);
  const mac = /Mac OS X (\d+)[._](\d+)/.exec(ua);
  if (ios) os = `iOS ${ios[1]}${ios[2] ? `.${ios[2]}` : ''}`;
  else if (android) os = `Android ${android[1]}`;
  else if (/Windows NT 10/.test(ua)) os = 'Windows 10/11';
  else if (/Windows NT/.test(ua)) os = 'Windows';
  else if (/CrOS/.test(ua)) os = 'ChromeOS';
  // Safari and Chrome freeze macOS at 10.15 in the user agent: say only macOS then.
  else if (mac) os = mac[1] === '10' && mac[2] === '15' ? 'macOS' : `macOS ${mac[1]}.${mac[2]}`;
  else if (/Linux/.test(ua)) os = 'Linux';
  return { browser, os };
}

function match(ua: string, re: RegExp, name: string): string | undefined {
  const m = re.exec(ua);
  return m ? `${name} ${m[1]}` : undefined;
}

/** What the reporter's browser and screen look like now. */
export function collectContext(route: string, host: Record<string, unknown> | undefined): FeedbackContext {
  const { browser, os } = parseUserAgent(navigator.userAgent);
  // The page's own scheme when it sets one (a theme switch), else the system's.
  const scheme = getComputedStyle(document.documentElement).colorScheme;
  const dark =
    scheme === 'dark' ||
    (scheme !== 'light' && typeof matchMedia === 'function' && matchMedia('(prefers-color-scheme: dark)').matches);
  let timeZone: string | undefined;
  try {
    timeZone = Intl.DateTimeFormat().resolvedOptions().timeZone;
  } catch {
    timeZone = undefined;
  }
  const { appVersion, ...rest } = host ?? {};
  const extra = Object.fromEntries(
    Object.entries(rest)
      // The intake's limits: up to 20 entries, names of 1-40 characters, values up to 200.
      .filter(([k, v]) => k.trim() !== '' && v !== undefined && v !== null && v !== '')
      .slice(0, 20)
      .map(([k, v]) => [k.slice(0, 40), text(v).slice(0, 200)]),
  );
  return {
    browser,
    os,
    viewportWidth: Math.round(window.innerWidth),
    viewportHeight: Math.round(window.innerHeight),
    pixelRatio: Math.min(10, Math.max(0.1, Math.round((window.devicePixelRatio || 1) * 100) / 100)),
    colorScheme: dark ? 'dark' : 'light',
    locale: navigator.language?.slice(0, 35),
    timeZone: timeZone?.slice(0, 64),
    route: route.slice(0, 300),
    appVersion: appVersion === undefined || appVersion === null ? undefined : text(appVersion).slice(0, 40),
    extra: Object.keys(extra).length ? extra : undefined,
  };
}

/** Any host value as text; never throws (functions, symbols, BigInts and cycles included). */
function text(value: unknown): string {
  if (typeof value === 'string') return value;
  try {
    return JSON.stringify(value) ?? String(value);
  } catch {
    try {
      return String(value);
    } catch {
      return '';
    }
  }
}
