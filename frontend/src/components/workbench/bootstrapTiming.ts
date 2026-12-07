export const BOOTSTRAP_SHOW_DELAY_MS = 200;
export const BOOTSTRAP_SLOW_HINT_DELAY_MS = 2500;
export const BOOTSTRAP_COMPLETE_DURATION_MS = 220;

// Detect initial document shell once before React replaces #root, so monotonic
// performance.now() handoff only runs for the cold HTML->React boot transition.
let initialDocumentBootPending =
  typeof document !== 'undefined' && document.querySelector('[data-app-bootstrap-initial]') !== null;

export function markInitialDocumentBootComplete() {
  initialDocumentBootPending = false;
}

export function resolveElapsedBootMs(syncWithDocumentBoot: boolean, elapsedMs?: number): number {
  if (typeof elapsedMs === 'number') {
    return Math.max(0, elapsedMs);
  }
  if (
    syncWithDocumentBoot &&
    initialDocumentBootPending &&
    typeof performance !== 'undefined' &&
    typeof performance.now === 'function'
  ) {
    return Math.max(0, performance.now());
  }
  return 0;
}
