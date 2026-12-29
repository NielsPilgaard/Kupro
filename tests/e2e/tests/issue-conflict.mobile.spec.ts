import { test } from './fixtures';
import { signInToProject } from './helpers';
import { saveOverANewerDescription } from './issue-conflict.shared';

test('keep a description draft when someone changed the text meanwhile on a phone', { tag: ['@flow:issue-conflict'] }, async ({ page }) => {
  const { workspace, project } = await signInToProject(page);
  await saveOverANewerDescription(page, workspace, project);
});
