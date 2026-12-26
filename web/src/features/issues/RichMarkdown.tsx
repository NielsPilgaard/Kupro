import { Paperclip } from 'lucide-react';
import Markdown, { type Components, defaultUrlTransform } from 'react-markdown';
import remarkGfm from 'remark-gfm';
import { ATTACHMENT_SCHEME, useAttachment } from '../../api/attachments';
import { useTranslation } from 'react-i18next';
import { splitImportBlock, type ImportBlock } from './importBlock';

/** Markdown for descriptions and comments; `attachment:ID` images and links resolve through the API (members only). */
export function RichMarkdown({ workspace, children }: { workspace: string; children: string }) {
  const { body, block } = splitImportBlock(children);
  return (
    <>
      <MarkdownBody workspace={workspace}>{body}</MarkdownBody>
      {block && <ImportBlockView workspace={workspace} block={block} />}
    </>
  );
}

// The server's summary for a feedback report's outline (FeedbackText.cs), shown in the user's language.
const PAGE_OUTLINE = 'Page outline';

// The block's "Field | Value" table reads as a key-value list: no English header row, muted keys.
const keyValue: Components = {
  thead: () => null,
  table: ({ children }) => <table className="my-1 w-full border-collapse text-sm">{children}</table>,
  tr: ({ children }) => <tr className="border-t border-line first:border-t-0">{children}</tr>,
  td: ({ children }) => <td className="py-1 pr-4 align-top first:w-1/3 first:text-mute">{children}</td>,
};

/** The collapsed block an import (ADR-019) or a feedback report leaves: read-only, outside the editable description. */
export function ImportBlockView({ workspace, block }: { workspace: string; block: ImportBlock }) {
  const { t } = useTranslation();
  return (
    <details className="mt-3 text-sm">
      <summary data-sensitive className="cursor-pointer text-mute select-none hover:text-ink">
        {block.source ? t('issue.importedFrom', { source: block.source }) : block.summary === PAGE_OUTLINE ? t('issue.pageOutline') : block.summary}
      </summary>
      <MarkdownBody workspace={workspace} components={keyValue}>
        {block.content}
      </MarkdownBody>
    </details>
  );
}

function MarkdownBody({ workspace, children, components }: { workspace: string; children: string; components?: Components }) {
  return (
    <div data-sensitive className="prose-kupro text-md">
      <Markdown
        remarkPlugins={[remarkGfm]}
        urlTransform={(url) => (url.startsWith(ATTACHMENT_SCHEME) ? url : defaultUrlTransform(url))}
        components={{
          img: ({ src, alt }) =>
            typeof src === 'string' && src.startsWith(ATTACHMENT_SCHEME) ? (
              <AttachmentImage workspace={workspace} id={src.slice(ATTACHMENT_SCHEME.length)} alt={alt ?? ''} />
            ) : (
              <img src={src} alt={alt ?? ''} />
            ),
          a: ({ href, children: label }) =>
            href?.startsWith(ATTACHMENT_SCHEME) ? (
              <AttachmentLink workspace={workspace} id={href.slice(ATTACHMENT_SCHEME.length)}>
                {label}
              </AttachmentLink>
            ) : (
              <a href={href} target="_blank" rel="noreferrer">
                {label}
              </a>
            ),
          ...components,
        }}
      >
        {children}
      </Markdown>
    </div>
  );
}

function AttachmentImage({ workspace, id, alt }: { workspace: string; id: string; alt: string }) {
  const { data } = useAttachment(workspace, id);
  if (!data?.downloadUrl) return <span className="inline-block h-24 w-40 rounded-r1 bg-sunk" aria-label={alt} />;
  return (
    <a href={data.downloadUrl} target="_blank" rel="noreferrer">
      <img src={data.downloadUrl} alt={alt} className="max-h-96 rounded-r1 border border-line" />
    </a>
  );
}

function AttachmentLink({ workspace, id, children }: { workspace: string; id: string; children: React.ReactNode }) {
  const { data } = useAttachment(workspace, id);
  return (
    <a href={data?.downloadUrl ?? undefined} target="_blank" rel="noreferrer" className="inline-flex items-center gap-1">
      <Paperclip size={14} strokeWidth={1.5} aria-hidden="true" />
      {children}
    </a>
  );
}
