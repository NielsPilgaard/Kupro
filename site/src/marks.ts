// Product marks for the switch links (design guide: product marks), the same files as the app's import picker.
// `site`: the vendor's brand rules allow it on a marketing page. Atlassian (Jira, Trello) and Microsoft (Azure DevOps)
// don't, so those show a dot in the brand colour instead (design guide: product marks; colours from the mark files).
import azureDevOps from '../../web/src/assets/marks/azure-devops.svg?url';
import github from '../../web/src/assets/marks/github.svg?url';
import jira from '../../web/src/assets/marks/jira.svg?url';
import linear from '../../web/src/assets/marks/linear.svg?url';
import monday from '../../web/src/assets/marks/monday.png?url';
import trello from '../../web/src/assets/marks/trello.svg?url';
import youtrack from '../../web/src/assets/marks/youtrack.svg?url';
import type { Page } from './i18n';
import type { Copy } from './i18n/en';

type Source = keyof Copy['switch']['sources'];

export const marks: Record<Source, { src: string; site: boolean; colour?: string }> = {
  jira: { src: jira, site: false, colour: '#0052CC' },
  azureDevOps: { src: azureDevOps, site: false, colour: '#0078D4' },
  linear: { src: linear, site: true },
  trello: { src: trello, site: false, colour: '#0052CC' },
  github: { src: github, site: true },
  monday: { src: monday, site: true },
  youtrack: { src: youtrack, site: true },
};

/** Every tracker Kupro imports from, with its switch page, in the order the site lists them. */
export const sources: [Page, Source][] = [
  ['switchJira', 'jira'],
  ['switchAzureDevOps', 'azureDevOps'],
  ['switchLinear', 'linear'],
  ['switchTrello', 'trello'],
  ['switchGithub', 'github'],
  ['switchMonday', 'monday'],
  ['switchYoutrack', 'youtrack'],
];

/** The mark's URL when the site may show it. */
export const siteMark = (source: Source): string | undefined => (marks[source].site ? marks[source].src : undefined);

/** The brand colour shown instead of a mark the site may not show. */
export const siteColour = (source: Source): string | undefined => (marks[source].site ? undefined : marks[source].colour);
