/** What Kupro uses of the widget in packages/feedback (its `FeedbackOptions` has the rest). */
export interface WidgetOptions {
  endpoint: string;
  locale: string;
  position: 'bottom-right' | 'bottom-left';
  buttonText?: string;
  accent?: string;
  context(): Record<string, unknown>;
  routePattern(): string;
  requestPattern(path: string): string;
  headers(): Promise<Record<string, string>>;
}

export interface WidgetModule {
  createFeedback(options: WidgetOptions): { destroy(): void };
}

/** The widget as every other site gets it, from this server: outside the bundle, and only fetched when it is on. */
export function loadWidget(): Promise<WidgetModule> {
  const url = `${window.location.origin}/feedback/feedback.js`;
  return import(/* @vite-ignore */ url) as Promise<WidgetModule>;
}

/** The names people gave things stay out of the action log: `/workspaces/acme/projects/WEB` → `:workspace`, `:project`. */
export const withoutNames = (path: string) =>
  path
    .replace(/\/workspaces\/[^/?]+/, '/workspaces/:workspace')
    .replace(/\/projects\/[^/?]+/, '/projects/:project')
    .replace(/\/labels\/[^/?]+/, '/labels/:label');
