import * as React from 'react';
import { createPortal } from 'react-dom';
import { clsx } from 'clsx';
import { twMerge } from 'tailwind-merge';

const VIEWPORT_MARGIN = 8;

export interface FloatingPopoverProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  anchorRef: React.RefObject<HTMLElement | null>;
  returnFocusRef?: React.RefObject<HTMLElement | null>;
  initialFocusRef?: React.RefObject<HTMLElement | null>;
  sideOffset?: number;
  align?: 'start' | 'end';
  id?: string;
  role?: React.AriaRole;
  'aria-label'?: string;
  'aria-labelledby'?: string;
  className?: string;
  children: React.ReactNode;
}

export function FloatingPopover({
  open,
  onOpenChange,
  anchorRef,
  returnFocusRef,
  initialFocusRef,
  sideOffset = 6,
  align = 'start',
  id,
  role = 'dialog',
  'aria-label': ariaLabel,
  'aria-labelledby': ariaLabelledBy,
  className,
  children,
}: FloatingPopoverProps) {
  const popupRef = React.useRef<HTMLDivElement>(null);

  React.useLayoutEffect(() => {
    if (!open) return;

    const updatePosition = () => {
      const anchor = anchorRef.current;
      const popup = popupRef.current;
      if (!anchor || !popup) return;

      const anchorRect = anchor.getBoundingClientRect();
      const popupRect = popup.getBoundingClientRect();
      const popupWidth = popupRect.width || popup.offsetWidth;
      const popupHeight = popupRect.height || popup.offsetHeight;
      const viewportWidth = window.innerWidth;
      const viewportHeight = window.innerHeight;

      let top = anchorRect.bottom + sideOffset;
      if (
        popupHeight > 0 &&
        top + popupHeight > viewportHeight - VIEWPORT_MARGIN &&
        anchorRect.top - popupHeight - sideOffset >= VIEWPORT_MARGIN
      ) {
        top = anchorRect.top - popupHeight - sideOffset;
      }
      const maxTop = Math.max(VIEWPORT_MARGIN, viewportHeight - popupHeight - VIEWPORT_MARGIN);
      top = Math.max(VIEWPORT_MARGIN, Math.min(top, maxTop));

      let left = align === 'end' ? anchorRect.right - popupWidth : anchorRect.left;
      const maxLeft = Math.max(VIEWPORT_MARGIN, viewportWidth - popupWidth - VIEWPORT_MARGIN);
      left = Math.max(VIEWPORT_MARGIN, Math.min(left, maxLeft));

      popup.style.top = `${Math.round(top)}px`;
      popup.style.left = `${Math.round(left)}px`;
    };

    updatePosition();
    window.addEventListener('resize', updatePosition, { passive: true });
    window.addEventListener('scroll', updatePosition, { capture: true, passive: true });
    return () => {
      window.removeEventListener('resize', updatePosition);
      window.removeEventListener('scroll', updatePosition, true);
    };
  }, [open, anchorRef, sideOffset, align]);

  React.useEffect(() => {
    if (!open) return;

    if (initialFocusRef?.current) {
      initialFocusRef.current.focus();
    }

    const handleMouseDown = (event: MouseEvent) => {
      const target = event.target as Node | null;
      if (!target) return;
      if (anchorRef.current?.contains(target) || popupRef.current?.contains(target)) {
        return;
      }
      onOpenChange(false);
    };

    const handleKeyDown = (event: KeyboardEvent) => {
      if (event.key !== 'Escape') return;
      event.preventDefault();
      event.stopPropagation();
      onOpenChange(false);
      (returnFocusRef?.current ?? anchorRef.current)?.focus();
    };

    document.addEventListener('mousedown', handleMouseDown);
    document.addEventListener('keydown', handleKeyDown);
    return () => {
      document.removeEventListener('mousedown', handleMouseDown);
      document.removeEventListener('keydown', handleKeyDown);
    };
  }, [open, onOpenChange, anchorRef, returnFocusRef, initialFocusRef]);

  if (!open || typeof document === 'undefined') {
    return null;
  }

  return createPortal(
    <div
      ref={popupRef}
      id={id}
      role={role}
      aria-label={ariaLabel}
      aria-labelledby={ariaLabelledBy}
      className={twMerge(clsx('fixed z-[1200]', className))}
    >
      {children}
    </div>,
    document.body
  );
}
