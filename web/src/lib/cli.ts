/** The CLI's default server; anywhere else a command has to name its own (ADR-018). */
export const hostedApp = 'https://app.kupro.dk';

export type Shell = 'windows' | 'unix';

export const shellHere = (): Shell => (navigator.userAgent.includes('Windows') ? 'windows' : 'unix');

export const installCommands: Record<Shell, string> = {
  windows: 'irm https://kupro.dk/install.ps1 | iex',
  unix: 'curl -fsSL https://kupro.dk/install.sh | sh',
};

/** What IT opens or allows when a company network or PC stops the CLI. */
export const itSetupUrl = 'https://github.com/NielsPilgaard/Kupro/blob/main/docs/it-setup.md';

/**
 * The commands that read a source from this machine (`--local`), one per line. The address is left as a placeholder
 * unless it is safe to paste into a shell unquoted; the token is always one, so it never lands in the page.
 */
export function localImportCommands({ shell, origin, workspace, kind, url, email }: { shell: Shell; origin: string; workspace: string; kind: string; url: string; email?: boolean }): string {
  const token = email ? '<email>:<token>' : '<token>';
  const trimmed = url.trim().replace(/\/+$/, '');
  const address = /^https?:\/\/[\w.:/%~-]+$/.test(trimmed) ? trimmed : '<https://...>';
  return [
    origin === hostedApp ? 'kupro login' : `kupro login --url ${origin}`,
    shell === 'windows' ? `$env:KUPRO_IMPORT_TOKEN = '${token}'` : `export KUPRO_IMPORT_TOKEN='${token}'`,
    `kupro import ${kind} --url "${address}" --local --workspace ${workspace}`,
  ].join('\n');
}
