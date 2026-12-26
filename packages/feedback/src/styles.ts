// The widget's CSS, inside its Shadow DOM: host CSS can't reach in and this can't leak out. Layout follows the picked
// prototypes (prototypes/feedback/01 and 03): a floating button, then a centred dialog led by the screenshot.

import { dark, font, light, mono } from './tokens';

const vars = (t: typeof light) =>
  Object.entries(t)
    .map(([name, value]) => {
      const css = name.replace(/[A-Z]/g, (c) => `-${c.toLowerCase()}`);
      return `--${css}: var(--kupro-feedback-${css}, ${value});`;
    })
    .join('');

export const css = `
:host { all: initial; }
.kf { ${vars(light)} color-scheme: light;
  --font: var(--kupro-feedback-font, ${font}); --mono: ${mono};
  --r1: 5px; --r2: 7px; --control: 36px; --scrim: rgb(0 0 0 / 0.35); --shadow: 0 24px 60px -12px rgb(0 0 0 / 0.45);
  --ease: cubic-bezier(0.2, 0, 0, 1); --dur: 160ms;
  font: 400 16px/1.4 var(--font); color: var(--ink); }
.kf[data-theme=dark] { ${vars(dark)} color-scheme: dark; }
@media (prefers-color-scheme: dark) { .kf[data-theme=auto] { ${vars(dark)} color-scheme: dark; } }
@media (prefers-reduced-motion: reduce) { .kf { --dur: 0ms; } }
*, *::before, *::after { box-sizing: border-box; }
button, textarea { font: inherit; color: inherit; }
button { cursor: pointer; }
button:disabled { cursor: default; }
:focus-visible { outline: 2px solid var(--acc); outline-offset: 1px; }
.vh { position: absolute; width: 1px; height: 1px; overflow: hidden; clip: rect(0 0 0 0); white-space: nowrap; }
.ico { width: 16px; height: 16px; flex: none; stroke: currentColor; fill: none; stroke-width: 1.5; stroke-linecap: round; stroke-linejoin: round; }

.fab { position: fixed; bottom: var(--kupro-feedback-bottom, calc(16px + env(safe-area-inset-bottom))); z-index: 2147483000; display: inline-flex; align-items: center;
  gap: 8px; height: 44px; padding: 0 16px 0 14px; border-radius: 999px; border: 0; background: var(--fab-bg, var(--ink));
  color: var(--fab-ink, var(--bg)); font-weight: 600; box-shadow: 0 6px 20px -6px rgb(0 0 0 / 0.5); }
.fab.right { right: 16px; } .fab.left { left: 16px; }
.fab:hover { filter: brightness(1.15); }
.fab[aria-busy=true] { opacity: 0.7; }

.scrim { position: fixed; inset: 0; z-index: 2147483001; background: var(--scrim); }
.card { position: fixed; left: 50%; top: 6vh; transform: translateX(-50%); z-index: 2147483002; width: min(720px, calc(100vw - 32px));
  max-height: 88vh; display: flex; flex-direction: column; background: var(--panel); border: 1px solid var(--line);
  border-radius: var(--r2); box-shadow: var(--shadow); animation: rise var(--dur) var(--ease); }
@keyframes rise { from { opacity: 0; transform: translate(-50%, 8px); } }
@media (max-width: 640px) { .card { inset: 0; top: 0; left: 0; transform: none; width: auto; max-height: none; border-radius: 0; border: 0; animation: none; } }
.card > header { display: flex; align-items: center; gap: 8px; padding: 12px 14px 0; }
.card h2 { font-size: 18px; margin: 0; flex: 1; font-weight: 600; }
.body { padding: 10px 14px 12px; display: flex; flex-direction: column; gap: 10px; overflow: auto; min-height: 0; }
.card > footer { display: flex; align-items: center; gap: 8px; padding: 10px 14px; border-top: 1px solid var(--line); }
.brand { margin-right: auto; font-size: 14px; color: var(--mute); }

.btn { display: inline-flex; align-items: center; justify-content: center; gap: 6px; height: var(--control); padding: 0 12px;
  border-radius: var(--r1); border: 1px solid var(--line); background: var(--panel); white-space: nowrap; }
.btn:hover:not(:disabled) { background: color-mix(in srgb, var(--acc) 13%, transparent); }
.btn.pri { background: var(--acc); border-color: var(--acc); color: var(--on-acc); font-weight: 600; }
.btn.pri:hover:not(:disabled) { background: var(--acc); filter: brightness(1.1); }
.btn.ghost { border-color: transparent; background: none; color: var(--mute); }
.btn.icon { padding: 0 8px; }
kbd { font: 13px var(--mono); border: 1px solid color-mix(in srgb, var(--on-acc) 40%, transparent); border-radius: 3px; padding: 0 4px; }
@media (max-width: 640px), (pointer: coarse) { kbd { display: none; } }

.shot { display: flex; justify-content: center; width: 100%; padding: 0; border: 1px solid var(--line); border-radius: var(--r1);
  background: var(--bg); cursor: crosshair; }
.shot.wait { align-items: center; max-height: min(36vh, 360px); color: var(--mute); cursor: default; }
@media (max-width: 640px) { .shot.wait { max-height: 200px; } }
.frame { position: relative; display: block; line-height: 0; }
.shot img { display: block; max-width: 100%; max-height: min(36vh, 360px); width: auto; height: auto; pointer-events: none; user-select: none; }
@media (max-width: 640px) { .shot img { max-height: 200px; } }
.shot.off { cursor: default; }
.shot.off img { opacity: 0.25; filter: grayscale(1); }
.mark { position: absolute; width: 28px; height: 28px; margin: -14px 0 0 -14px; border: 3px solid var(--bad); border-radius: 50%;
  box-shadow: 0 0 0 3px color-mix(in srgb, var(--bad) 25%, transparent); pointer-events: none; }
.shotbar { display: flex; flex-wrap: wrap; align-items: center; gap: 6px 14px; font-size: 15px; color: var(--mute); }
.toggle { display: inline-flex; align-items: center; gap: 8px; }
.shotbar label { display: inline-flex; align-items: center; gap: 8px; color: var(--ink); }
.link { border: 0; background: none; padding: 0; color: var(--acc-ink); text-decoration: underline; font-size: inherit; }
.switch { position: relative; width: 38px; height: 22px; flex: none; border: 0; border-radius: 999px; background: var(--line); padding: 0; }
.switch[aria-checked=true] { background: var(--acc); }
.switch::after { content: ''; position: absolute; top: 3px; left: 3px; width: 16px; height: 16px; border-radius: 50%; background: var(--panel); transition: left var(--dur); }
.switch[aria-checked=true]::after { left: 19px; }

.ask { display: flex; flex-direction: column; gap: 4px; }
.choices { display: flex; flex-wrap: wrap; gap: 10px 24px; }
.choice { display: flex; flex-direction: column; gap: 4px; }
.chips { display: flex; flex-wrap: wrap; gap: 6px; }
.chip { height: var(--control); padding: 0 12px; border: 1px solid var(--line); border-radius: var(--r1); background: var(--panel); }
.chip:hover { background: color-mix(in srgb, var(--acc) 13%, transparent); }
.chip[aria-pressed=true] { border-color: var(--acc); background: color-mix(in srgb, var(--acc) 13%, transparent); font-weight: 600; }
textarea { width: 100%; min-height: 4.5em; resize: vertical; border: 1px solid var(--line); border-radius: var(--r1);
  background: var(--panel); padding: 10px 12px; line-height: 1.45; }
textarea:focus { outline: 2px solid var(--acc); outline-offset: -1px; border-color: transparent; }
.err { color: var(--bad); font-size: 15px; margin: 0; }
.note { font-size: 15px; color: var(--mute); margin: 0; }
details { font-size: 15px; border: 1px solid var(--line); border-radius: var(--r1); background: var(--bg); }
summary { cursor: pointer; padding: 6px 10px; color: var(--acc-ink); }
details .in { padding: 0 10px 10px; display: flex; flex-direction: column; gap: 6px; max-height: 220px; overflow: auto; }
details b { font-size: 14px; }
pre { margin: 0; font: 13px/1.45 var(--mono); white-space: pre-wrap; word-break: break-word; color: var(--mute); }

.toast { position: fixed; left: 50%; bottom: calc(24px + env(safe-area-inset-bottom)); transform: translateX(-50%); z-index: 2147483003;
  background: var(--ink); color: var(--bg); padding: 10px 16px; border-radius: var(--r2); box-shadow: var(--shadow);
  display: flex; gap: 10px; align-items: center; width: max-content; max-width: min(calc(100vw - 32px), 460px); }
.flash { position: fixed; inset: 0; z-index: 2147483003; background: var(--panel); opacity: 0; pointer-events: none; animation: flash 260ms var(--ease); }
@keyframes flash { 30% { opacity: 0.6; } }
`;
