---
title: 'Kupro — UI prototypes'
description: >-
  Clickable HTML mockups made before any React code, so the owner can pick a direction for a feature. Not shipped,
  not linted, not translated. One folder per feature; the chosen direction is recorded in the feature's task file.
status: 'Living'
purpose: 'Explains what the prototypes folder is, how it is organised, and where decisions about it are recorded.'
---

# Kupro — UI prototypes

## TL;DR

- Throwaway HTML mockups that compare **design directions** for a feature before it is built. Open the files in a browser.
- **Not product code**: not shipped, not linted, not translated, no tests. The rules for real UI are in the
  [design guide](../docs/design-guide.md); prototypes borrow its tokens but may cut corners.
- One folder per feature: `prototypes/<feature>/`, with an `index.html` gallery and numbered files
  (`01-<idea>.html` …). Each file is self-contained: inline CSS and JS, no CDN, fonts or images.
- The direction the owner picks is recorded in the feature's task file, not here.

## Folders

| Folder | Feature | Task |
|---|---|---|
| [import/](import/index.html) | Import from other trackers: ten directions | [Task 023](../tasks/completed/023-import-framework.md) |
| [switch/](switch/index.html) | Public-site `/switch/<source>` pages: three directions | [Task 024](../tasks/completed/024-import-jira.md) |
| [time/](time/index.html) | Time registration: three directions | [Task 034](../tasks/completed/034-time-registration.md) |
| [monday-columns/](monday-columns/index.html) | Import wizard: which Monday column holds what, per board: three directions | [Task 027](../tasks/027-import-github-monday-youtrack.md) |
| [ai-connections/](ai-connections/index.html) | Workspace settings → AI: own Scaleway key, own EU endpoint, what runs where: three directions | [Task 035](../tasks/035-ai-connections.md) |
| [voice-control/](voice-control/index.html) | Push to talk for changes, navigation and dictation: three directions | [Task 036](../tasks/completed/036-voice-control.md) |
| [site-pillars/](site-pillars/index.html) | Public-site landing page: how voice, AI-native, speed and EU hosting stand out: three directions | [Task 050](../tasks/completed/050-site-polish.md) |
| [beta/](beta/index.html) | Public-site `/beta` page: join the private beta waitlist: two directions | [Task 040](../tasks/completed/040-launch-access.md) |
| [operator/](operator/index.html) | Operator backoffice: waitlist, invites, beta workspaces: three directions | [Task 040](../tasks/completed/040-launch-access.md) |
| [onboarding/](onboarding/index.html) | First-run voice question: a card, a full-screen step or a banner: three directions | [Task 037](../tasks/completed/037-onboarding.md) |
| [ai-hours/](ai-hours/index.html) | Ask for more AI hours when they run out, and the operator's requests and usage views: three directions, and `pick.html` to compare and pick | [Task 043](../tasks/completed/043-ai-hours-request.md) |
| [outbox/](outbox/index.html) | Operator → Outbox: messages Kupro gave up on, to retry or delete: a table, grouped by reason, or a queue, and `pick.html` | [Task 044](../tasks/completed/044-outbox.md) |
| [ui-review/](ui-review/index.html) | Readability and structure: type scale (1× to 1.5×), three issue panel layouts with relation search, three new-issue dialogs, three admin navigations with members pages | [Task 046](../tasks/completed/046-ui-review-prototypes.md) |
| [feedback/](feedback/index.html) | Feedback widget: three button placements and forms (floating popover, header side sheet, edge tab with screenshot first), the report as an issue, Settings → Feedback, and three simpler Settings → Feedback directions (guided setup, a card per site, live preview) | [Task 047](../tasks/047-feedback-widget.md) |
| [site-story/](site-story/index.html) | Public site: three landing directions around "the tracker updates itself" (one demo, two halves, the chores), each placing the founder note differently, and four Features pages (catalogue, chapters, parity table, live chapters) | [Task 053](../tasks/completed/053-site-story.md) |
| [persona-pages/](persona-pages/index.html) | Public site: the default landing page and five persona pages (AI developers, standups, no typing, EU tech, capacity), each with its own hero, mock and section order, in Danish and English | [Task 080](../tasks/080-persona-pages.md) |
| [phone-nav/](phone-nav/index.html) | Getting around on a phone: a drawer, a bottom tab bar or a "Go to" sheet: three directions, and 04 (picked) joining the last two | [Task 042](../tasks/completed/042-phone-navigation.md) |
| [import-epics/](import-epics/index.html) | Import wizard: which Epics become projects: a third choice next to the folds, a step of its own, or inside the Projects step (picked) | [Task 055](../tasks/completed/055-import-epics-as-projects.md) |
| [project-budget/](project-budget/index.html) | A project's hour budget: in the plan, on a budgets page or in project settings: three directions | [Task 058](../tasks/completed/058-project-hour-budget.md) |
| [voice-report/](voice-report/index.html) | Send a failed voice command to Kupro, with consent: in the card, a second step or a dialog, plus the person's own list with the workspace switch, and the operator review | [Task 059](../tasks/completed/059-voice-reports.md) |

## Conventions

- Sample data is realistic and the same across a feature's files, so directions compare on equal terms.
- Each page says it is a prototype. Light theme by default (or the system's dark setting), with a theme toggle.
- A setting shared across a folder's files (such as the text size in `ui-review/`) is kept in `localStorage`. Firefox
  keeps it per file when pages are opened from disk: serve the folder over HTTP (`npx serve prototypes`) to carry it over.
- Colours and fonts come from the token block copied at the top of each file, mirroring `web/src/styles/tokens.css`.
- When a direction is chosen, record it (and the runner-up) in the task's spec. The folder can stay as a reference or be
  deleted once the feature ships.
