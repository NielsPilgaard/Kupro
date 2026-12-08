const IMPORT_BLOCK = /\n*<details>\n<summary>([^\n<]*)<\/summary>\n\n([\s\S]*)<\/details>\s*$/;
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
 * An import's collapsed block at the end of a description (ADR-019). Only this exact shape: raw HTML stays off, and the
 * inside goes back through Markdown, so imported text can't bring any markup of its own.
 */
export function splitImportBlock(markdown: string): { body: string; block?: ImportBlock } {
  const match = IMPORT_BLOCK.exec(markdown);
  if (!match) return { body: markdown };
  const summary = match[1] ?? '';
  return {
    body: markdown.slice(0, match.index),
    block: { summary, source: SUMMARY.exec(summary)?.[1], content: match[2] ?? '', raw: markdown.slice(match.index).replace(/^\n+/, '') },
  };
}

/** Puts an edited body back in front of the import block, so editing a description never touches the block. */
export function joinImportBlock(body: string, raw: string | undefined): string {
  if (!raw) return body;
  const text = body.trimEnd();
  return text ? `${text}\n\n${raw}` : raw;
}
