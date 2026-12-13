import { describe, expect, it } from 'vitest';
import { hostedApp, localImportCommands } from './cli';

const ado = { shell: 'windows', origin: hostedApp, workspace: 'acme', kind: 'azure-devops', url: 'https://dev.azure.com/acme/' } as const;

describe('local import commands', () => {
  it('names the address and workspace, and leaves the token to the person', () => {
    expect(localImportCommands(ado).split('\n')).toEqual([
      'kupro login',
      "$env:KUPRO_IMPORT_TOKEN = '<token>'",
      'kupro import azure-devops --url "https://dev.azure.com/acme" --local --workspace acme',
    ]);
  });

  it('signs in to a self-hosted server, and takes a Jira email with the token', () => {
    const [login, token] = localImportCommands({ ...ado, shell: 'unix', origin: 'https://kupro.example.com', kind: 'jira', email: true }).split('\n');
    expect(login).toBe('kupro login --url https://kupro.example.com');
    expect(token).toBe("export KUPRO_IMPORT_TOKEN='<email>:<token>'");
  });

  it('never puts shell syntax from the address field into the command', () => {
    for (const url of ['', 'dev.azure.com/acme', 'https://x.dk/$(calc)', 'https://x.dk/"; calc', 'https://x.dk/`calc`'])
      expect(localImportCommands({ ...ado, url })).toContain('--url "<https://...>"');
  });
});
