import { useEffect, useState } from 'react';
import { useDeferredSkeleton } from '../../hooks/useDeferredSkeleton';
import {
  BOOTSTRAP_SHOW_DELAY_MS,
  BOOTSTRAP_SLOW_HINT_DELAY_MS,
  resolveElapsedBootMs,
} from './bootstrapTiming';

interface BootstrapLoadingViewProps {
  label?: string;
  ariaLabel?: string;
  slowHint?: string;
  syncWithDocumentBoot?: boolean;
  elapsedMs?: number;
  onVisible?: () => void;
}

export function BootstrapLoadingView({
  label = 'Đang tải không gian làm việc…',
  ariaLabel = 'Đang tải không gian làm việc',
  slowHint = 'Đang kết nối máy chủ…',
  syncWithDocumentBoot = false,
  elapsedMs,
  onVisible,
}: BootstrapLoadingViewProps) {
  const [elapsed] = useState(() => resolveElapsedBootMs(syncWithDocumentBoot, elapsedMs));
  const remainingShowDelay = Math.max(0, Math.round(BOOTSTRAP_SHOW_DELAY_MS - elapsed));
  const remainingSlowHintDelay = Math.max(0, Math.round(BOOTSTRAP_SLOW_HINT_DELAY_MS - elapsed));
  const alreadyRevealedByDocument = remainingShowDelay === 0;

  const visible = useDeferredSkeleton(true, remainingShowDelay);
  const showSlowHint = useDeferredSkeleton(true, remainingSlowHintDelay);

  useEffect(() => {
    if (visible) {
      onVisible?.();
    }
  }, [visible, onVisible]);

  return (
    <div
      className="app-bootstrap"
      role="status"
      aria-label={ariaLabel}
      data-loading-phase={visible ? 'visible' : 'reserved'}
    >
      {visible && (
        <div
          className={
            alreadyRevealedByDocument
              ? 'app-bootstrap-top-track'
              : 'app-bootstrap-top-track app-bootstrap-top-track--enter'
          }
          aria-hidden="true"
        >
          <div className="app-bootstrap-top-bar" />
        </div>
      )}
      {showSlowHint && (
        <p className="app-bootstrap-slow-hint" data-bootstrap-slow-hint="">
          {slowHint}
        </p>
      )}
      <span className="sr-only">{label}</span>
    </div>
  );
}

export function BootstrapCompletionBar() {
  return (
    <div
      className="app-bootstrap-top-track app-bootstrap-top-track--completing"
      aria-hidden="true"
      data-bootstrap-completing=""
    >
      <div className="app-bootstrap-top-bar app-bootstrap-top-bar--completing" />
    </div>
  );
}
