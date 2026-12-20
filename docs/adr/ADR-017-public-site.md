---
title: 'ADR-017: Public Website'
status: 'Accepted'
date: '2026-10-18'
authors: 'Niels'
tags: ['frontend', 'marketing', 'hosting', 'i18n']
supersedes: ''
superseded_by: ''
description: >-
  The public website (landing, pricing, legal pages) is a static Astro site in site/, in English and Danish, sharing
  the app's design tokens and self-hosted fonts. It is served by its own nginx container on the apex domain; the app
  moves to the app. subdomain. The landing page
  makes one promise and one claim per section; the Features page shows everything.
---

# ADR-017: Public Website

## TL;DR

- Astro, built to static HTML with no client JavaScript by default, in `site/`. Bun runs it, like `web/` ([ADR-003](ADR-003-frontend-stack.md)).
- English at `/`, Danish at `/da/`; every string comes from a locale file ([ADR-011](ADR-011-i18n.md)). Visitors arriving from outside the site go to the Danish page when they chose Danish before; a browser that lists Danish first only gets a banner offering the Danish page ([Decision](#decision)). The language switch is remembered.
- Same tokens (`web/src/styles/tokens.css`) and fonts as the app ([design-guide.md](../design-guide.md)); no third-party requests.
- Own container (`site`, nginx) on the apex domain; the app moves to `app.<domain>`. Aspire runs it locally ([ADR-012](ADR-012-aspire.md)).
- Story order: one promise (the tracker is up to date without anyone updating it), then one claim each for the meeting agent, agents, the delivery plan, and speed and the EU. Everything else is on the Features page (`/features`, `/da/funktioner`).
- Agent-ready: every page has a Markdown twin (`Accept: text/markdown` or `.md`), plus `/llms.txt` and `/.well-known/mcp.json`; robots.txt allows search, agents and training.
- News page (`/news`, `/da/nyheder`) from `site/src/changelog.ts`; a weekly workflow (`changelog.yml`) has Claude draft each entry from the week's `feat` commits as a PR for review.

## Status

**Accepted**

## Context

Pricing ([ADR-013](ADR-013-seats-billing.md)), cookies and the legal drafts are settled in the look book
(`docs/design/public-pages/`), and the app is close to its first deploy (task 013). Visitors need a landing page, a
pricing page and the legal pages before the first external user.

The app is a React SPA behind login ([ADR-003](ADR-003-frontend-stack.md)): fine for a tool, poor for pages that
search engines must read and that should load instantly on a phone. The public pages change rarely and hold no state.

## Decision

- **Astro static site** in `site/`, output `static`. Pages are `.astro` components; no React islands unless a page
  needs more interaction than the plain scripts in IMP-005 give.
- **Languages**: Astro i18n routing, `en` default without prefix, `da` under `/da/`. Copy lives in
  `site/src/i18n/{en,da}.ts`; pages never contain literal copy. Legal text is long-form, so each legal page is one
  HTML partial per language in `site/src/legal/{en,da}/`, carried over from the drafts; Danish legal text follows
  the in-house legal review (manual step E2).
- **Language pick** (2026-12-09, [task 050](../../tasks/completed/050-site-polish.md); revised 2026-12-18): nginx redirects an
  English page (302) to its Danish twin when the visitor came from outside the site and chose Danish before. The
  browser's language never redirects, as Google advises for multilingual sites: when `Accept-Language` lists Danish
  first and no language was chosen, nginx marks the English page (`data-lang-suggest`, via `sub_filter`) and a
  one-line banner offers the Danish page or staying in English. Both links choose, so the banner goes away. English is
  the fallback, and Danish pages never redirect or show the banner. The language switch links carry `?lang=`, which
  sets the `kupro_lang` cookie for a year. Internal links (a legal page's "English version") never redirect, agents
  asking for Markdown never do, and search engines find both languages through hreflang. Done server-side, not in
  JavaScript: no script to block rendering, and English visitors pay nothing.
- **Design**: imports the app's `tokens.css` and the same `@fontsource` packages, so there is one palette and the
  [design guide](../design-guide.md) rules apply unchanged (no hex or font names outside `tokens.css`). Light and dark
  follow the visitor's system setting.
- **No tracking, no banner.** The site sets one cookie, `kupro_lang`, and only when the visitor uses the language
  switch: a preference they asked for, so it needs no consent. The app sets only strictly necessary sign-in storage.
  A footer line and a cookie page say so.
- **Hosting**: its own `site` service (nginx with the built files), behind Dokploy's Traefik on the apex domain, with
  `www.` redirecting to it (301, in `site/nginx.conf`). The app and API move to `app.<domain>`, so the SPA's routes and the site's never collide.
- **Landing story** (revised 2026-12-13, [task 053](../../tasks/completed/053-site-story.md)): the hero makes one promise and
  shows it, as the list of chores after a standup ticks itself off. Then one claim per section, each with a small
  picture and a link to its chapter on the Features page: the meeting agent, agents, the delivery plan, and speed and
  the EU. It ends with the switch links, the price and a note from the founder.
- **Features page** (2026-12-13, [task 053](../../tasks/completed/053-site-story.md)): seven chapters (track, plan, talk, agents,
  move, trust, one team), each led by something to look at or try, with every feature listed under it. A new feature
  goes in its chapter's `list` in both locale files.
- **Agent-ready**: agents read the site as well as people. After the build, `site/integrations/agents.mjs` turns each
  page's `<main>` into a Markdown twin (`pricing.html` → `pricing.md`) and writes `/llms.txt` and
  `/.well-known/mcp.json` (the app's `/mcp`). nginx serves the twin when `Accept` names `text/markdown`, with
  `Vary: Accept` and a `Link: rel="alternate"` header; `<head>` has the same link. robots.txt carries
  `Content-Signal: search=yes, ai-input=yes, ai-train=yes`: the more agents know Kupro, the better.

## Consequences

### Positive

- **POS-001**: Pages are plain HTML and CSS: fast on any connection, readable by search engines, nothing to hydrate.
- **POS-002**: One set of tokens and fonts for app and site; a palette change lands in both.
- **POS-003**: The site deploys and scales separately from the app and has no access to it.

### Negative

- **NEG-001**: A second JavaScript project to keep up to date (Astro, fonts), though small and build-time only.
- **NEG-002**: The app's URL changes to `app.<domain>` before the first deploy: the Keycloak redirect URIs, the
  `api-public-url` parameter and DNS follow (deploy runbook).

## Alternatives Considered

### Public routes in the web SPA

- **ALT-001**: **Description**: Landing and pricing as TanStack Router routes in `web/`.
- **ALT-002**: **Rejection Reason**: The visitor downloads the app bundle to read a landing page, and search engines
  see an empty shell unless we add pre-rendering, which the app doesn't otherwise need.

### Hand-written HTML

- **ALT-003**: **Description**: Static HTML and CSS files like the look book, no build step.
- **ALT-004**: **Rejection Reason**: The header, footer and every string repeat across about 14 pages in two
  languages; i18n by copy-paste breaks ADR-011.

### Hosted site builder (Webflow, Framer)

- **ALT-005**: **Description**: Build the site in a hosted no-code tool.
- **ALT-006**: **Rejection Reason**: US vendors ([ADR-006](ADR-006-eu-vendor-policy.md)), and the site would drift
  from the design tokens.

## Implementation Notes

- **IMP-001**: [Task 019](../../tasks/completed/019-public-site.md) builds the site, its container and the Aspire resource.
- **IMP-002**: `site/Dockerfile` builds with Bun and copies `dist/` into `nginx:alpine`; build context is the repo
  root so the site can import `web/src/styles/tokens.css`.
- **IMP-003**: The look book stays in `docs/design/public-pages/` as the design record; the site is the source of
  truth for the live copy.
- **IMP-004**: The Markdown is generated from the built HTML (turndown), so it can't drift from the page. nginx picks
  it with a regex on `Accept`, not full q-value ranking; browsers never send `text/markdown`. Check a change with
  [agentready.md/tools](https://agentready.md/tools) and `curl -sI -H 'Accept: text/markdown' <url>`.
- **IMP-005**: The beta page ([task 040](../../tasks/completed/040-launch-access.md)) has the site's first script,
  `public/beta.js`: same origin, no dependencies, no words of its own. It posts the waitlist form to the app's API and
  switches between steps the page already holds. The CSP allows `script-src 'self'` and `connect-src` to the app's
  origin, which `site/Dockerfile` fills in from `PUBLIC_APP_URL`. The landing hero (`public/hero.js`) and the
  Features page (`public/features.js`) have one each, on the same terms ([task 053](../../tasks/completed/053-site-story.md)):
  the first ticks off the chores once, the second runs the demos. Both pages read complete without them, and controls
  that need the script stay hidden until it runs (`data-js`), or `disabled` when they hold sample text. The other pages stay script-free.
- **IMP-006**: The language pick's English → Danish map is generated after the build from each page's hreflang link
  (`site/integrations/lang.mjs` → `dist/lang.conf`), and the Dockerfile moves it into nginx's snippets, so a new page
  needs no nginx change. It only runs in the container: `astro dev` under `aspire run` never redirects. Check a change
  with `curl -sI -b kupro_lang=da <url>/pricing` (redirects) and
  `curl -s -H 'Accept-Language: da' <url>/pricing | grep data-lang-suggest` (banner).

## Related Decisions

- [ADR-003](ADR-003-frontend-stack.md) — the app's frontend; the site shares its toolchain and tokens
- [ADR-004](ADR-004-hosting.md) — the `site` service and the domain split
- [ADR-006](ADR-006-eu-vendor-policy.md) — no third-party fonts, analytics or embeds
- [ADR-011](ADR-011-i18n.md) — English and Danish copy
- [ADR-012](ADR-012-aspire.md) — the `site` resource in the AppHost
- [ADR-013](ADR-013-seats-billing.md) — the prices the pricing page shows
