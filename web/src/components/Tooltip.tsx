import { cloneElement, useId, useState, type ReactElement, type ReactNode } from 'react';

/**
 * A short text over its trigger on hover and keyboard focus (design guide: ink on paper, like a toast). Fixed to the
 * viewport, so a row's or card's overflow doesn't clip it. No text: the trigger alone.
 */
export function Tooltip({ text, children }: { text: ReactNode; children: ReactElement<Record<string, unknown>> }) {
  const id = useId();
  const [at, setAt] = useState<{ x: number; y: number } | null>(null);
  const show = (e: { currentTarget: Element }) => {
    const r = e.currentTarget.getBoundingClientRect();
    setAt({ x: r.left + r.width / 2, y: r.top });
  };
  const hide = () => setAt(null);

  // One tree shape with or without text, so the trigger is never remounted (it may hold focus).
  return (
    <>
      {cloneElement(children, {
        'aria-describedby': text && at ? id : undefined,
        onMouseEnter: show,
        onMouseLeave: hide,
        onFocus: show,
        onBlur: hide,
      })}
      {text && at && (
        <span
          id={id}
          role="tooltip"
          style={{ left: at.x, top: at.y }}
          className="pointer-events-none fixed z-50 max-w-xs -translate-x-1/2 -translate-y-[calc(100%+4px)] rounded-r1 bg-ink px-2 py-1 text-xs break-words text-bg shadow-float"
        >
          {text}
        </span>
      )}
    </>
  );
}
