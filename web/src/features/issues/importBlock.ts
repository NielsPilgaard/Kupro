// An import's summary is on a line of its own; a report's outline isn't, and is the only one-line form taken: people
// write that form by hand, and what they wrote stays editable.
const IMPORT_BLOCK = /\n*<details>(?:\n<summary>([^\n<]*)|<summary>(Page outline))<\/summary>\n\n([\s\S]*)<\/details>\s*$/;
// The server's summary text (ImportDescription.Block); the source name is shown through i18n.
const SUMMARY = /^Imported from (.+)$/;

export interface ImportBlock {
  summary: string;
  /** The source's name when the summary has the server's shape, so it can be shown in the user's language. */
  source?: string;
  content: string;
  /** The block as stored, without the newlines that separate it from the body. */
  raw: string;
}

/**
 * The collapsed block at the end of a description: an import's (ADR-019) or a feedback report's page outline (task 047).
 * Only this exact shape: raw HTML stays off, and the inside goes back through Markdown, so the text in it can't bring any
 * markup of its own.
 */
export function splitImportBlock(markdown: string): { body: string; block?: ImportBlock } {
  const match = IMPORT_BLOCK.exec(markdown);
  if (!match) return { body: markdown };
  const summary = match[1] ?? match[2] ?? '';
  return {
    body: markdown.slice(0, match.index),
    block: { summary, source: SUMMARY.exec(summary)?.[1], content: match[3] ?? '', raw: markdown.slice(match.index).replace(/^\n+/, '') },
  };
}

/** Puts an edited body back in front of the import block, so editing a description never touches the block. */
export function joinImportBlock(body: string, raw: string | undefined): string {
  if (!raw) return body;
  const text = body.trimEnd();
  return text ? `${text}\n\n${raw}` : raw;
}
