import React, { useEffect, useRef } from 'react';

/**
 * Accessible frame for the hand-built modals: a labelled dialog that closes on
 * Escape, moves focus inside when it opens and back when it closes, and scrolls
 * on short screens (e.g. 393 × 852) instead of cutting off its top and bottom.
 */
export const ModalFrame: React.FC<{
  titleId: string;
  onClose: () => void;
  className: string;
  children: React.ReactNode;
}> = ({ titleId, onClose, className, children }) => {
  const box = useRef<HTMLDivElement>(null);
  const close = useRef(onClose);
  close.current = onClose;

  useEffect(() => {
    const opener = document.activeElement as HTMLElement | null;
    box.current?.querySelector<HTMLElement>('input, select, textarea, button')?.focus();
    const onKey = (event: KeyboardEvent) => {
      if (event.key === 'Escape') close.current();
    };
    window.addEventListener('keydown', onKey);
    return () => {
      window.removeEventListener('keydown', onKey);
      opener?.focus?.();
    };
  }, []);

  return (
    <div className="fixed inset-0 z-50 flex justify-center overflow-y-auto bg-black/75 backdrop-blur-sm p-4">
      <div
        ref={box}
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        className={`my-auto w-full max-h-[calc(100dvh-2rem)] overflow-y-auto ${className}`}
      >
        {children}
      </div>
    </div>
  );
};
