export type ServerWarmupStatus = 'idle' | 'warming' | 'slow' | 'ready';

const DEFAULT_SLOW_DELAY_MS = 2500;
const DEFAULT_RETRY_DELAY_MS = 3000;
const MAX_WARMUP_ATTEMPTS = 3;

let status: ServerWarmupStatus = 'idle';
let activeFlight: Promise<void> | null = null;
let slowTimer: ReturnType<typeof setTimeout> | null = null;
let retryTimer: ReturnType<typeof setTimeout> | null = null;
let generation = 0;
const listeners = new Set<() => void>();

function notify(): void {
  for (const listener of listeners) {
    listener();
  }
}

function setStatus(next: ServerWarmupStatus): void {
  if (status === next) return;
  status = next;
  notify();
}

function clearTimers(): void {
  if (slowTimer !== null) {
    clearTimeout(slowTimer);
    slowTimer = null;
  }
  if (retryTimer !== null) {
    clearTimeout(retryTimer);
    retryTimer = null;
  }
}

function wait(ms: number): Promise<void> {
  return new Promise((resolve) => {
    retryTimer = setTimeout(() => {
      retryTimer = null;
      resolve();
    }, ms);
  });
}

function isRetryableGatewayStatus(httpStatus: number): boolean {
  return httpStatus === 502 || httpStatus === 503 || httpStatus === 504;
}

export function getServerWarmupStatus(): ServerWarmupStatus {
  return status;
}

export function subscribeServerWarmup(listener: () => void): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

export function startServerWarmup(options?: {
  slowDelayMs?: number;
  retryDelayMs?: number;
}): Promise<void> {
  if (typeof window === 'undefined' || typeof fetch !== 'function') {
    return Promise.resolve();
  }
  if (status === 'ready') {
    return Promise.resolve();
  }
  if (activeFlight) {
    return activeFlight;
  }

  const runGeneration = ++generation;
  const slowDelayMs = options?.slowDelayMs ?? DEFAULT_SLOW_DELAY_MS;
  const retryDelayMs = options?.retryDelayMs ?? DEFAULT_RETRY_DELAY_MS;

  setStatus('warming');
  slowTimer = setTimeout(() => {
    slowTimer = null;
    if (runGeneration === generation && status === 'warming') {
      setStatus('slow');
    }
  }, slowDelayMs);

  const probe = async () => {
    try {
      for (let attempt = 1; attempt <= MAX_WARMUP_ATTEMPTS; attempt++) {
        if (runGeneration !== generation) return;
        try {
          const response = await fetch('/health/live', {
            method: 'GET',
            cache: 'no-store',
          });
          if (runGeneration !== generation) return;
          if (response.ok) {
            clearTimers();
            setStatus('ready');
            return;
          }
          if (!isRetryableGatewayStatus(response.status) || attempt === MAX_WARMUP_ATTEMPTS) {
            break;
          }
        } catch {
          if (runGeneration !== generation || attempt === MAX_WARMUP_ATTEMPTS) {
            break;
          }
        }
        await wait(retryDelayMs);
      }
      if (runGeneration === generation) {
        clearTimers();
        setStatus('idle');
      }
    } finally {
      if (runGeneration === generation) {
        activeFlight = null;
      }
    }
  };

  activeFlight = probe();
  return activeFlight;
}

export function resetServerWarmupForTest(): void {
  generation++;
  clearTimers();
  activeFlight = null;
  status = 'idle';
  notify();
}
