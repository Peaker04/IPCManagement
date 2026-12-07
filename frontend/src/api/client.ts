import { clearSessionState } from '../store/clearSessionState';
import { resolveHttpErrorMessage } from '../utils/errorMessages';
import type { ApiResponse, LoginResponse } from '../types';

export class ApiError extends Error {
  status: number;
  errors?: string[];
  code?: string;
  lockedDates: string[];

  constructor(status: number, message: string, errors?: string[], code?: string, lockedDates: string[] = []) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.errors = errors;
    this.code = code;
    this.lockedDates = lockedDates;
  }
}

function resolveBaseUrl(): string {
  if (typeof window !== 'undefined' && window.location?.origin && window.location.origin !== 'null') {
    return `${window.location.origin}/api`;
  }
  return 'http://localhost:5262/api';
}

const currentToken = () => typeof localStorage === 'undefined' ? null : localStorage.getItem('ipc_v3_token');
const renewalChain = new Map<string, string>();
let refreshFlight: { token: string; promise: Promise<string> } | null = null;

function sessionChanged(): ApiError {
  return new ApiError(401, 'Phiên đăng nhập đã thay đổi. Vui lòng tải lại dữ liệu.', undefined, 'SESSION_CHANGED');
}

function isRenewedTo(expected: string | null, actual: string | null): boolean {
  if (expected === actual) return true;
  if (!expected || !actual) return false;
  let cursor: string | undefined = expected;
  const visited = new Set<string>();
  while (cursor && !visited.has(cursor)) {
    visited.add(cursor);
    const next = renewalChain.get(cursor);
    if (next === actual) return true;
    cursor = next;
  }
  return false;
}

function requireSameSession(token: string | null): void {
  const current = currentToken();
  if (!isRenewedTo(token, current)) throw sessionChanged();
}

function expireSession(token: string | null): void {
  if (!isRenewedTo(token, currentToken())) throw sessionChanged();
  if (typeof localStorage !== 'undefined') clearSessionState('expired');
  renewalChain.clear();
  if (typeof window !== 'undefined') {
    const event = new CustomEvent('ipc:session-expired', { cancelable: true });
    const notHandledInPlace = window.dispatchEvent(event);
    if (notHandledInPlace && !window.location.pathname.includes('/login')) {
      window.location.href = '/login';
    }
  }
}

function refreshAccessToken(token: string): Promise<string> {
  if (refreshFlight?.token === token) return refreshFlight.promise;
  const promise = (async () => {
    const response = await fetch(`${resolveBaseUrl()}/auth/refresh`, {
      method: 'POST', credentials: 'same-origin', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ accessToken: token }),
    });
    if (currentToken() !== token) throw sessionChanged();
    if (!response.ok) throw new ApiError(response.status, 'Không thể gia hạn phiên đăng nhập. Vui lòng thử lại.');
    const envelope = await response.json() as ApiResponse<LoginResponse>;
    if (currentToken() !== token) throw sessionChanged();
    const result = envelope.data;
    if (!envelope.success || !result?.accessToken || !result.user?.userId) {
      throw new ApiError(502, 'Phản hồi gia hạn phiên không hợp lệ.');
    }
    const previousUser = JSON.parse(localStorage.getItem('ipc_v3_user') || '{}');
    if (previousUser.userId && previousUser.userId !== result.user.userId) throw sessionChanged();
    localStorage.setItem('ipc_v3_token', result.accessToken);
    localStorage.setItem('ipc_v3_user', JSON.stringify(result.user));
    renewalChain.set(token, result.accessToken);
    if (typeof window !== 'undefined') window.dispatchEvent(new Event('ipc:session-refreshed'));
    return result.accessToken;
  })().finally(() => {
    if (refreshFlight?.promise === promise) refreshFlight = null;
  });
  refreshFlight = { token, promise };
  return promise;
}

/** Shared JSON/download transport; only an explicit auth rejection permits one replay. */
export async function authenticatedFetch(url: string, options: RequestInit = {}): Promise<Response> {
  const target = new URL(url, resolveBaseUrl());
  if (target.origin !== new URL(resolveBaseUrl()).origin) throw new ApiError(400, 'Địa chỉ API không thuộc hệ thống.');
  let token = currentToken();
  const headers = Object.fromEntries([...new Headers(options.headers)].map(([name, value]) => [
    name === 'authorization' ? 'Authorization' : name === 'content-type' ? 'Content-Type' : name, value,
  ]));
  delete headers['x-operational-mode'];
  headers['X-Operational-Mode'] = (typeof localStorage === 'undefined' ? null : localStorage.getItem('ipc_v3_mode')) || 'DEFAULT';
  if (token) headers.Authorization = `Bearer ${token}`;
  const isAuthRequest = /\/api\/auth\/(login|refresh|logout|revoke)\/?$/i.test(target.pathname);
  const requestOptions: RequestInit = isAuthRequest
    ? { ...options, credentials: options.credentials ?? 'same-origin', headers }
    : { ...options, headers };
  const send = () => fetch(target.toString(), requestOptions);
  let response = await send();
  requireSameSession(token);
  if (response.status === 401 && token && !isAuthRequest) {
    // Another request may already have rotated this same session while this one was in flight.
    const latest = currentToken();
    if (latest !== token) {
      token = latest;
    } else {
      try {
        token = await refreshAccessToken(token);
      } catch (cause) {
        if (cause instanceof ApiError && cause.code !== 'SESSION_CHANGED' && (cause.status === 400 || cause.status === 401)) expireSession(token);
        throw cause;
      }
    }
    if (options.body instanceof ReadableStream) throw new ApiError(401, 'Phiên đã gia hạn. Vui lòng gửi lại yêu cầu tải dữ liệu.');
    headers.Authorization = `Bearer ${token}`;
    response = await send();
    requireSameSession(token);
  }
  if (response.status === 401 && !isAuthRequest) {
    expireSession(token);
    throw new ApiError(401, 'Phiên đăng nhập đã hết hạn.');
  }
  return response;
}

const inFlightGetRequests = new Map<string, Promise<unknown>>();

export async function apiClient<T>(endpoint: string, options: RequestInit = {}): Promise<T> {
  const token = currentToken();
  const headers = new Headers(options.headers);
  if (!(options.body instanceof FormData) && !headers.has('Content-Type')) headers.set('Content-Type', 'application/json');
  const url = endpoint.startsWith('http') ? endpoint : `${resolveBaseUrl()}${endpoint.startsWith('/') ? '' : '/'}${endpoint}`;
  const method = (options.method || 'GET').toUpperCase();
  const canDeduplicate = method === 'GET' && !options.signal && !options.body;
  const mode = (typeof localStorage === 'undefined' ? null : localStorage.getItem('ipc_v3_mode')) || 'DEFAULT';
  const dedupKey = canDeduplicate ? `${token ?? 'anon'}:${mode}:${url}` : '';
  if (canDeduplicate) {
    const existing = inFlightGetRequests.get(dedupKey);
    if (existing) return existing as Promise<T>;
  }
  const execute = async (): Promise<T> => {
    const response = await authenticatedFetch(url, { ...options, headers });
    let data: unknown;
    try { data = await response.json(); } catch { data = null; }
    requireSameSession(token);
    if (!response.ok) {
      const apiResp = data as ApiResponse | null;
      if (response.status === 409 && apiResp?.code === 'MODE_UNAVAILABLE' && typeof window !== 'undefined') {
        window.dispatchEvent(new Event('ipc:mode-unavailable'));
      }
      throw new ApiError(response.status, apiResp?.message?.trim() || resolveHttpErrorMessage(response.status), apiResp?.errors, apiResp?.code, apiResp?.lockedDates);
    }
    if (data && typeof data === 'object' && 'success' in data && 'data' in data) return (data as ApiResponse<T>).data;
    return data as T;
  };
  const promise = execute().finally(() => {
    if (canDeduplicate && inFlightGetRequests.get(dedupKey) === promise) {
      inFlightGetRequests.delete(dedupKey);
    }
  });
  if (canDeduplicate) {
    inFlightGetRequests.set(dedupKey, promise);
  }
  return promise;
}
