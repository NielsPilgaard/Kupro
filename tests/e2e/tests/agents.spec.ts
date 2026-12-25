import { execFileSync } from 'node:child_process';
import { mkdtempSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import type { APIRequestContext } from '@playwright/test';
import { expect, test } from './fixtures';
import { signInToProject } from './helpers';

// ADR-001 end to end: a token made in the web app drives the CLI and MCP against the same stack, until it's revoked.
// KUPRO_CLI is the CLI binary (e2e.yml builds it); without it the CLI half is skipped.
const cli = process.env.KUPRO_CLI;

test('an API token drives the CLI and MCP until it is revoked', { tag: ['@flow:api-token', '@flow:cli-sign-in', '@flow:cli-issues', '@flow:mcp-tools', '@flow:mcp-issues', '@smoke'] }, async ({ page, baseURL }) => {
  const { workspace, project } = await signInToProject(page);
  const name = `e2e ${Date.now()}`;

  await page.goto(`/w/${workspace}/settings/agents`);
  await page.getByLabel('Token name, e.g. laptop').fill(name);
  await page.getByRole('button', { name: 'Create token' }).click();
  const secret = (await page.locator('code').filter({ hasText: /^kp_pat_/ }).textContent())!.trim();
  const row = page.getByRole('listitem').filter({ hasText: name });
  await expect(row).toBeVisible();

  if (cli) {
    const config = join(mkdtempSync(join(tmpdir(), 'kupro-e2e-')), 'config.json');
    const kupro = (...args: string[]) =>
      execFileSync(cli, [...args, '--url', baseURL!], { env: { ...process.env, KUPRO_CONFIG: config, KUPRO_NO_BROWSER: '1' }, encoding: 'utf8' });
    kupro('token', 'set', secret);
    const created = JSON.parse(kupro('issue', 'create', '-w', workspace, '-p', project, '-t', `CLI ${name}`, '--json')) as { key: string };
    kupro('issue', 'update', created.key, '-w', workspace, '--state', 'in-progress');
    const listed = JSON.parse(kupro('issue', 'list', '-w', workspace, '-p', project, '--json')) as { items?: { key: string; state: string }[] } | { key: string; state: string }[];
    const items = Array.isArray(listed) ? listed : (listed.items ?? []);
    expect(items.find((i) => i.key === created.key)?.state).toBe('inProgress');
    kupro('issue', 'delete', created.key, '-w', workspace, '--yes');
    expect(() => kupro('issue', 'get', created.key, '-w', workspace)).toThrow(`${created.key} was deleted by`);
  }

  const mcp = mcpClient(page.request, secret);
  const tools = (await mcp('tools/list')) as { tools: { name: string }[] };
  expect(tools.tools.map((t) => t.name)).toEqual(expect.arrayContaining(['create_issues', 'update_issues', 'get_issue']));
  const [made] = (await mcp('tools/call', { name: 'create_issues', arguments: { workspace, issues: [{ project, title: `MCP ${name}` }] } })) as { key: string }[];
  await mcp('tools/call', { name: 'update_issues', arguments: { workspace, items: [{ key: made!.key, changes: { state: 'done' } }] } });
  await page.goto(`/w/${workspace}/p/${project}?view=list&issue=${made!.key}`);
  await expect(page.getByRole('complementary').getByLabel('Title')).toHaveValue(`MCP ${name}`);
  await expect(page.getByRole('complementary').getByRole('img', { name: 'Done' }).first()).toBeVisible();

  // Revoked: the token stops working at once.
  await page.goto(`/w/${workspace}/settings/agents`);
  await row.getByRole('button', { name: 'Revoke' }).click();
  await expect(row).toHaveCount(0);
  const refused = await page.request.get(`/api/v1/workspaces/${workspace}/projects`, { headers: { authorization: `Bearer ${secret}` } });
  expect(refused.status()).toBe(401);
});

/** A minimal MCP client over the streamable HTTP transport (the server is stateless). Returns the structured result. */
function mcpClient(request: APIRequestContext, token: string) {
  let id = 0;
  return async (method: string, params: object = {}) => {
    const response = await request.post('/mcp', {
      headers: { authorization: `Bearer ${token}`, accept: 'application/json, text/event-stream' },
      data: { jsonrpc: '2.0', id: ++id, method, params },
    });
    expect(response.ok(), await response.text()).toBe(true);
    const text = await response.text();
    const json = text.trimStart().startsWith('{') ? text : text.split('\n').find((l) => l.startsWith('data: '))!.slice(6);
    const message = JSON.parse(json) as { result?: { structuredContent?: unknown; content?: { text: string }[]; isError?: boolean }; error?: unknown };
    expect(message.error, JSON.stringify(message.error)).toBeUndefined();
    const result = message.result!;
    if (method !== 'tools/call') return result;
    expect(result.isError, JSON.stringify(result.content)).toBeFalsy();
    const structured = result.structuredContent as { result?: unknown } | undefined;
    return structured?.result ?? structured ?? JSON.parse(result.content![0]!.text);
  };
}
