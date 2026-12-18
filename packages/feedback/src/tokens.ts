// The widget's design tokens (docs/design-guide.md, Kobber): the only file in the package with colours and font
// names. A host overrides them with CSS custom properties on any ancestor of the widget, e.g.
// `--kupro-feedback-accent: #7a2c5e`.

export const light = {
  bg: '#f2f4f3',
  panel: '#ffffff',
  sunk: '#e7ecea',
  line: '#d3dbd8',
  ink: '#16201d',
  mute: '#56655f',
  acc: '#2c7a6a',
  accInk: '#246859',
  onAcc: '#ffffff',
  bad: '#b3393b',
};

export const dark: typeof light = {
  bg: '#0f1514',
  panel: '#161f1d',
  sunk: '#0b100f',
  line: '#25322e',
  ink: '#e2ece8',
  mute: '#8fa29b',
  acc: '#5bb8a3',
  accInk: '#6cc4af',
  onAcc: '#08130f',
  bad: '#ee6e6e',
};

export const font = "'Hanken Grotesk Variable', system-ui, -apple-system, 'Segoe UI', sans-serif";
export const mono = "'Fragment Mono', ui-monospace, Consolas, monospace";

/** Dark text or light text, whichever reads better on a `#rrggbb` background. */
export function textOn(hex: string): string {
  const n = parseInt(hex.slice(1), 16);
  const channel = (v: number) => {
    const c = v / 255;
    return c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4;
  };
  const lum = 0.2126 * channel((n >> 16) & 255) + 0.7152 * channel((n >> 8) & 255) + 0.0722 * channel(n & 255);
  return lum > 0.4 ? light.ink : light.panel;
}
