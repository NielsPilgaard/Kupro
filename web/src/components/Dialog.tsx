import { useEffect, useRef, type KeyboardEvent, type ReactNode } from 'react';

/**
 * A modal over the page: focus moves in, stays in, and returns to the opener; Esc cancels. `labelledBy` names it by a
 * heading inside instead of `label`, for a name that holds what people wrote: feedback reports copy an aria-label.
 */
export function Dialog({ label, labelledBy, focusKey, onClose, children }: { label: string; labelledBy?: string; focusKey: string; onClose(): void; children: ReactNode }) {
  const ref = useRef<HTMLDivElement>(null);
  const focusable = () => [...(ref.current?.querySelectorAll<HTMLElement>('input, select, textarea, button, a[href]') ?? [])].filter((el) => !el.hasAttribute('disabled'));

  useEffect(() => {
    const opener = document.activeElement as HTMLElement | null;
    return () => opener?.focus();
  }, []);

  useEffect(() => {
    const first = ref.current?.querySelector<HTMLElement>('[data-autofocus]') ?? focusable()[0];
    first?.focus();
  }, [focusKey]);

  const onKeyDown = (e: KeyboardEvent) => {
    // A modal: the app's single-key shortcuts don't reach the page behind it.
    e.stopPropagation();
    if (e.key === 'Escape') {
      e.preventDefault();
      onClose();
    }
    if (e.key === 'Tab') {
      const all = focusable();
      const [first, last] = [all[0], all[all.length - 1]];
      if (e.shiftKey && document.activeElement === first) {
        e.preventDefault();
        last?.focus();
      } else if (!e.shiftKey && document.activeElement === last) {
        e.preventDefault();
        first?.focus();
      }
    }
  };

  return (
    <div className="fixed inset-0 z-40 flex items-start justify-center overflow-auto bg-scrim px-4 pt-[10vh] pb-4">
      <div
        ref={ref}
        role="dialog"
        aria-modal="true"
        aria-label={labelledBy ? undefined : label}
        aria-labelledby={labelledBy}
        onKeyDown={onKeyDown}
        className="flex w-full max-w-[520px] min-w-0 flex-col gap-3 rounded-r2 border border-line bg-panel p-4 text-ink shadow-float"
      >
        {children}
      </div>
    </div>
  );
}
