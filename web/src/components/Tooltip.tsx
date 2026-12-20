import { cloneElement, useId, useState, type ReactElement, type ReactNode } from 'react';

/**
 * A short text over its trigger on hover and keyboard focus (design guide: ink on paper, like a toast). Fixed to the
 * viewport, so a row's or card's overflow doesn't clip it. No text: the trigger alone.
 */
export function Tooltip({ text, children }: { text: ReactNode; children: ReactElement<Record<string, unknown>> }) {
  const id = useId();
  const [at, setAt] = useState<{ x: number; y: number } | null>(null);
  // Hover and focus each hold it open: leaving with the pointer keeps it while the trigger has focus.
  const [hovered, setHovered] = useState(false);
  const [focused, setFocused] = useState(false);
  const show = (e: { currentTarget: Element }) => {
    const r = e.currentTarget.getBoundingClientRect();
    // Centred on the trigger, but kept half of max-w-xs (10rem) plus a margin from the viewport's sides.
    const half = 10 * parseFloat(getComputedStyle(document.documentElement).fontSize) + 8;
    setAt({ x: Math.min(Math.max(r.left + r.width / 2, half), window.innerWidth - half), y: r.top });
  };

  // One tree shape with or without text, so the trigger is never remounted (it may hold focus).
  return (
    <>
      {cloneElement(children, {
        'aria-describedby': text && at && (hovered || focused) ? id : undefined,
        onMouseEnter: (e: { currentTarget: Element }) => (setHovered(true), show(e)),
        onMouseLeave: () => setHovered(false),
        onFocus: (e: { currentTarget: Element }) => (setFocused(true), show(e)),
        onBlur: () => setFocused(false),
      })}
      {text && at && (hovered || focused) && (
        <span
          id={id}
          role="tooltip"
          data-sensitive
          style={{ left: at.x, top: at.y }}
          className="pointer-events-none fixed z-50 w-max max-w-xs -translate-x-1/2 -translate-y-[calc(100%+4px)] rounded-r1 bg-ink px-2 py-1 text-xs break-words text-bg shadow-float"
        >
          {text}
        </span>
      )}
    </>
  );
}
