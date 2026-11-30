import { test as base } from '@playwright/test';
import { userFile, users } from './users';

/** `test` signed in as the worker's own user. parallelIndex stays the same when a worker restarts after a failure. */
export const test = base.extend({
  storageState: async ({}, use, info) => use(userFile((info.parallelIndex % users) + 1)),
});

export { expect } from '@playwright/test';
