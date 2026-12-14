import { describe, expect, it } from 'vitest';
import { localImportCommands } from './cli';

const ado = { shell: 'windows', origin: 'https://app.kupro.dk', workspace: 'acme', kind: 'azure-devops', url: 'https://dev.azure.com/acme/' } as const;

describe('local import commands', () => {
  it('names the address and workspace, and leaves the token to the person', () => {
    expect(localImportCommands(ado).split('\n')).toEqual([
      'kupro login --url https://app.kupro.dk',
      "$env:KUPRO_IMPORT_TOKEN = '<token>'",
      'kupro import azure-devops --url "https://dev.azure.com/acme" --local --workspace acme',
    ]);
  });

  it('takes an email with the token for Jira Cloud, and the token alone for Jira Data Center', () => {
    const token = (url: string, email = '') => localImportCommands({ ...ado, shell: 'unix', kind: 'jira', url, email }).split('\n')[1];
    for (const cloud of [token('https://acme.atlassian.net/'), token(''), token('https://jira.acme.com', 'a@acme.com')])
      expect(cloud).toBe("export KUPRO_IMPORT_TOKEN='<email>:<token>'");
    expect(token('https://jira.acme.com')).toBe("export KUPRO_IMPORT_TOKEN='<token>'");
  });

  it('never puts shell syntax from the address field into the command', () => {
    for (const url of ['', 'dev.azure.com/acme', 'https://x.dk/$(calc)', 'https://x.dk/"; calc', 'https://x.dk/`calc`'])
      expect(localImportCommands({ ...ado, url })).toContain('--url "<https://...>"');
  });

  it('never puts shell syntax from the page address into the command', () => {
    for (const workspace of ['acme;calc', 'acme calc', '$(calc)', 'acme\ncalc', 'acme\n', '-acme'])
      expect(localImportCommands({ ...ado, workspace }).split('\n')[2]).toMatch(/ --workspace "<workspace>"$/);
    expect(localImportCommands({ ...ado, workspace: 'acme-2' })).toMatch(/ --workspace acme-2$/);
  });
});
