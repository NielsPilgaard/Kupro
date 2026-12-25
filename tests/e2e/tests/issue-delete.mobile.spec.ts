import { test } from './fixtures';
import { signInToProject } from './helpers';
import { deleteFromThePanel } from './issue-delete.shared';

test('delete an issue and its sub-issue on a phone', { tag: ['@flow:issue-delete'] }, async ({ page }) => {
  const { workspace, project } = await signInToProject(page);
  await deleteFromThePanel(page, workspace, project);
});
