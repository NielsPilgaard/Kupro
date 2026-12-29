// Every user-facing flow (web) and agent flow (CLI, MCP), ADR-023. Each needs a test tagged `@flow:<id>`;
// `bun run flows:check` fails otherwise. `gap` marks a flow the E2E stack can't run yet: it is listed in the check's
// output and in task 039 until it is closed, never silently skipped.
export type Flow = { id: string; area: string; name: string; gap?: string };

export const flows: Flow[] = [
  { id: 'sign-in', area: 'Account', name: 'Sign in' },
  { id: 'sign-out', area: 'Account', name: 'Sign out' },
  { id: 'onboarding', area: 'Account', name: 'Create a workspace' },
  { id: 'language', area: 'Account', name: 'Switch language EN/DA' },
  { id: 'first-run', area: 'Account', name: 'First-run voice question' },

  { id: 'project-create', area: 'Projects', name: 'Create a project' },

  { id: 'issue-create', area: 'Issues', name: 'Create an issue (dialog, C)' },
  { id: 'issue-edit', area: 'Issues', name: 'Edit fields' },
  { id: 'issue-state', area: 'Issues', name: 'Change state' },
  { id: 'board-drag', area: 'Issues', name: 'Drag on the board' },
  { id: 'sub-issues', area: 'Issues', name: 'Sub-issues' },
  { id: 'relations', area: 'Issues', name: 'Relations' },
  { id: 'issue-delete', area: 'Issues', name: 'Delete an issue and its sub-issues' },
  { id: 'issue-conflict', area: 'Issues', name: 'Keep your text when someone changed the description meanwhile' },
  { id: 'panel-outside', area: 'Issues', name: 'Close the issue panel by clicking outside it' },

  { id: 'list', area: 'Views', name: 'List view' },
  { id: 'board', area: 'Views', name: 'Board view' },
  { id: 'paging', area: 'Views', name: 'Paging as you scroll' },
  { id: 'filters', area: 'Views', name: 'Filters' },
  { id: 'palette', area: 'Views', name: 'Command palette' },
  { id: 'search', area: 'Views', name: 'Search' },

  { id: 'comments', area: 'Collaboration', name: 'Comments' },
  { id: 'attachments', area: 'Collaboration', name: 'Attachments' },
  { id: 'activity', area: 'Collaboration', name: 'Activity feed' },
  { id: 'realtime', area: 'Collaboration', name: 'Realtime (two browser contexts)' },

  { id: 'sprint-plan', area: 'Planning', name: 'Plan a sprint' },
  { id: 'sprint-close', area: 'Planning', name: 'Close a sprint with a split carry-over' },
  { id: 'burndown', area: 'Planning', name: 'Burndown' },
  { id: 'delivery-plan', area: 'Planning', name: 'Delivery plan' },

  { id: 'invite', area: 'Members', name: 'Invite' },
  { id: 'role-change', area: 'Members', name: 'Change a role' },
  { id: 'billing-access', area: 'Members', name: 'Billing access' },
  { id: 'guest', area: 'Members', name: 'Guest' },

  { id: 'log-time', area: 'Time', name: 'Log time' },
  { id: 'timesheet', area: 'Time', name: 'Week timesheet' },
  { id: 'close-with-time', area: 'Time', name: 'Close with time' },
  { id: 'team-time-export', area: 'Time', name: 'Team time export' },

  { id: 'workspace-export', area: 'Data', name: 'Workspace export' },
  { id: 'csv-import', area: 'Data', name: 'CSV import' },
  { id: 'snapshot-import', area: 'Data', name: 'Snapshot import' },
  { id: 'epics-import', area: 'Data', name: 'Import Epics as projects' },
  { id: 'import-resume', area: 'Data', name: 'Continue an import setup in another browser, reconnect a source' },
  { id: 'feedback-keys', area: 'Data', name: 'Feedback button: add a site, see it go live, move the button, stop it (task 047)' },
  { id: 'feedback-emails', area: 'Data', name: 'Someone who sent feedback confirms their address, hears when it is fixed, and stops the emails (task 047)' },
  { id: 'feedback-notify', area: 'Data', name: "An inbox an Owner adds to a site confirms, then hears about the site's new reports (task 079)" },

  { id: 'own-feedback', area: 'Data', name: 'Report a problem with Kupro from its own feedback button (task 047, beta stack)' },

  { id: 'meeting', area: 'Meeting', name: 'Meeting agent' },

  { id: 'voice', area: 'Voice', name: 'Voice control with the keyboard (Ctrl+Space, type instead, apply, open)' },
  { id: 'voice-phone', area: 'Voice', name: 'Voice control on a 360 px phone (thumb button, sheet, undo, dictation)' },
  { id: 'voice-report', area: 'Voice', name: 'Send a failed command to Kupro, delete it, operator review, workspace switch' },
  { id: 'phone-nav', area: 'Shell', name: 'Phone navigation: tab bar, Projects and More sheets, over an issue' },

  { id: 'operator-waitlist', area: 'Beta', name: 'Operator: waitlist with filters' },
  { id: 'operator-invites', area: 'Beta', name: 'Operator: invite an email, void, log' },
  { id: 'beta-invite', area: 'Beta', name: 'Confirm the waitlist, accept a beta invite, create a workspace' },
  {
    id: 'ai-hours',
    area: 'Beta',
    name: 'Ask for more AI hours, the operator grants, the microphone works again (task 043, beta stack)',
  },
  {
    id: 'operator-outbox',
    area: 'Beta',
    name: 'Operator: retry or delete an email Kupro gave up on (task 044)',
    gap: 'An email is given up only after a day of failures, which the stack can’t age. OutboxTests and the web tests cover it.',
  },

  { id: 'api-token', area: 'Agents', name: 'API token create and revoke' },
  { id: 'cli-sign-in', area: 'Agents', name: 'CLI sign-in with a token' },
  { id: 'cli-issues', area: 'Agents', name: 'CLI issue create, list, update' },
  { id: 'mcp-tools', area: 'Agents', name: 'MCP list tools' },
  { id: 'mcp-issues', area: 'Agents', name: 'MCP create and update an issue' },
];
