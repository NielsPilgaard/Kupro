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
 * The commands that read a source from this machine (`--local`), one per line. The address and the workspace (from the
 * page's own address, so a link can put anything there) are left as placeholders unless they are safe to paste into a shell; the token is always one, so it never lands in the page. `email` is
 * the email field of a source that has one: Jira Cloud signs in with it, Jira Data Center with the token alone. Login
 * always names this server, or the CLI would use the one it signed in to last.
 */
export function localImportCommands({ shell, origin, workspace, kind, url, email }: { shell: Shell; origin: string; workspace: string; kind: string; url: string; email?: string }): string {
  const trimmed = url.trim().replace(/\/+$/, '');
  const withEmail = email !== undefined && (!!email.trim() || !trimmed || /^https?:\/\/[^/]+\.atlassian\.net(\/|$)/i.test(trimmed));
  const token = withEmail ? '<email>:<token>' : '<token>';
  const address = /^https?:\/\/[\w.:/%~-]+$/.test(trimmed) ? trimmed : '<https://...>';
  const slug = /^[a-z0-9][a-z0-9-]*[a-z0-9]$/.test(workspace) ? workspace : '"<workspace>"';
  return [
    `kupro login --url ${origin}`,
    shell === 'windows' ? `$env:KUPRO_IMPORT_TOKEN = '${token}'` : `export KUPRO_IMPORT_TOKEN='${token}'`,
    `kupro import ${kind} --url "${address}" --local --workspace ${slug}`,
  ].join('\n');
}
