import type { Dispatch, SetStateAction } from 'react';
import type { useSearchParams } from 'react-router-dom';
import { serverStateCache } from '../../../store/serverStateCache';
import { workspaceSessionStore } from '../../../store/workspaceSessionStore';
import type { MrxBatchSummary, ReconciliationBatchSummary } from '../../../api/mrxApi';
import { isServiceDate, isIsoDate, weekStartFor } from '../../../utils/dates';
import type { CustomerOption } from '../../../types';
import type { LineStatusFilter } from '../ReconciliationLinesFilterToolbar';

import { ApiError } from '../../../api/client';

export function belongsToCustomer(batch: { customerCode?: string; customerId?: string } | null, customer: string) {
  return !customer || Boolean(batch && (batch.customerCode === customer || batch.customerId === customer));
}

export function classifyReconciliationScopeError(scopeError: Error | null | undefined) {
  const isForbidden = scopeError instanceof ApiError && scopeError.status === 403;
  const isModeConflict = scopeError instanceof ApiError && scopeError.status === 409 && scopeError.code === 'MODE_UNAVAILABLE';
  const isConflict = scopeError instanceof ApiError && scopeError.status === 409 && !isModeConflict;
  const displayedError = isForbidden || isConflict || isModeConflict ? null : scopeError;
  return { isForbidden, isModeConflict, isConflict, displayedError };
}

type Setter<T> = Dispatch<SetStateAction<T>>;

interface ScopeActionDeps {
  customers: CustomerOption[];
  customerCode: string;
  selectedMonth: string;
  selectedWeek: string;
  serviceDate: string;
  batchId: string;
  activeReportTab: string;
  catalogLoading: boolean;
  catalogError: Error | null | undefined;
  clearExplicitBatchId: () => void;
  setHasUserSwitchedScope: Setter<boolean>;
  setError: Setter<Error | null>;
  setLineStatusFilter: (filter: LineStatusFilter) => void;
  setCustomerCode: Setter<string>;
  setBatches: Setter<MrxBatchSummary[]>;
  setHasBatchesLoaded: Setter<boolean>;
  setIsLoading: Setter<boolean>;
  setIsFetching: Setter<boolean>;
  setBatchId: (id: string, customer?: string) => void;
  setServiceDate: (date: string) => void;
  setData: Setter<ReconciliationBatchSummary | null>;
  setLoadedScope: Setter<string>;
  setSearchParams: ReturnType<typeof useSearchParams>[1];
  setSelectedWeek: Setter<string>;
  setSelectedMonth: Setter<string>;
}

export function useReconciliationScopeActions({
  customers, customerCode, selectedMonth, selectedWeek, serviceDate, batchId, activeReportTab,
  catalogLoading, catalogError, clearExplicitBatchId, setHasUserSwitchedScope, setError,
  setLineStatusFilter, setCustomerCode, setBatches, setHasBatchesLoaded, setIsLoading,
  setIsFetching, setBatchId, setServiceDate, setData, setLoadedScope, setSearchParams,
  setSelectedWeek, setSelectedMonth,
}: ScopeActionDeps) {
  const handleSelectCustomer = (nextCode: string) => {
    if (nextCode === customerCode) return;
    const c = customers.find((item) => item.customerCode === nextCode);
    clearExplicitBatchId();
    setHasUserSwitchedScope(true);
    setError(null);
    setLineStatusFilter('ALL');
    setCustomerCode(nextCode);
    const warmBatchesEntry = c?.customerId
      ? serverStateCache.get<MrxBatchSummary[]>(`mrx_recon_month_batches_${c.customerId}_${selectedMonth}`)
      : null;
    const warmBatches = warmBatchesEntry && !warmBatchesEntry.isStale && Array.isArray(warmBatchesEntry.data)
      ? warmBatchesEntry.data
      : null;
    const warmTargetBatch = warmBatches?.[0];
    const warmMatchedByWeek = warmTargetBatch?.weekStartDate === weekStartFor(serviceDate);
    const warmBatchId = warmTargetBatch?.batchId || '';
    const warmDate = warmMatchedByWeek && isServiceDate(serviceDate)
      ? serviceDate
      : (warmTargetBatch?.weekStartDate || serviceDate);
    const warmSummaryKey = warmBatchId ? `mrx_recon_${warmBatchId}_${warmDate}` : '';
    const warmFallbackKey = warmBatchId && warmTargetBatch ? `mrx_recon_${warmBatchId}_${warmTargetBatch.weekStartDate}` : '';
    const warmSummaryEntry = warmSummaryKey ? serverStateCache.get<ReconciliationBatchSummary>(warmSummaryKey) : null;
    const warmFallbackEntry = warmFallbackKey && warmFallbackKey !== warmSummaryKey ? serverStateCache.get<ReconciliationBatchSummary>(warmFallbackKey) : null;
    const primaryWarmSummary = warmSummaryEntry && !warmSummaryEntry.isStale ? warmSummaryEntry.data : null;
    const fallbackWarmSummary = warmFallbackEntry && !warmFallbackEntry.isStale ? warmFallbackEntry.data : null;
    const warmSummary = primaryWarmSummary ?? fallbackWarmSummary;
    const resolvedWarmDate = warmSummary && !primaryWarmSummary && warmTargetBatch
      ? warmTargetBatch.weekStartDate
      : warmDate;
    const resolvedWarmKey = warmBatchId ? `mrx_recon_${warmBatchId}_${resolvedWarmDate}` : '';

    if (warmBatches && warmTargetBatch && warmSummary) {
      setBatches(warmBatches);
      setHasBatchesLoaded(true);
      setIsLoading(false);
      setIsFetching(false);
      setBatchId(warmBatchId, nextCode);
      setServiceDate(resolvedWarmDate);
      setData(warmSummary);
      setLoadedScope(resolvedWarmKey);
      if (c) {
        workspaceSessionStore.setScope({
          customerCode: nextCode,
          customerId: c.customerId,
          customerName: c.customerName,
          batchId: warmBatchId,
          serviceDate: resolvedWarmDate,
          weekStartDate: warmTargetBatch.weekStartDate,
        });
      }
      setSearchParams((curr) => {
        const next = new URLSearchParams(curr);
        if (c?.customerId) next.set('customerId', c.customerId);
        else if (nextCode) next.set('customerId', nextCode);
        next.set('batchId', warmBatchId);
        next.set('date', resolvedWarmDate);
        return next;
      }, { replace: true });
      return;
    }

    setBatches(warmBatches ?? []);
    setData(null);
    setLoadedScope('');
    setHasBatchesLoaded(false);
    setIsFetching(false);
    setIsLoading(activeReportTab === 'lines');
    setBatchId('', nextCode);
    if (c) {
      workspaceSessionStore.setScope({
        customerCode: nextCode,
        customerId: c.customerId,
        customerName: c.customerName,
        batchId: '',
      });
    }
    setSearchParams((curr) => {
      const next = new URLSearchParams(curr);
      if (c?.customerId) next.set('customerId', c.customerId);
      else if (nextCode) next.set('customerId', nextCode);
      next.delete('batchId');
      return next;
    }, { replace: true });
  };

  const handleSelectBatch = (b: MrxBatchSummary) => {
    const nextId = b.batchId;
    const nextDate = b?.weekStartDate || serviceDate;
    const cachedEntry = serverStateCache.get<ReconciliationBatchSummary>(`mrx_recon_${nextId}_${nextDate}`);
    const cached = cachedEntry && !cachedEntry.isStale ? cachedEntry.data : undefined;
    setHasUserSwitchedScope(true);
    if (!cached && activeReportTab === 'lines') setIsLoading(true);
    else if (activeReportTab !== 'lines') {
      setIsLoading(false);
      setIsFetching(false);
    }
    setError(null);
    setLineStatusFilter('ALL');
    setBatchId(nextId);
    if (b) {
      setSelectedWeek(b.weekStartDate);
      setServiceDate(b.weekStartDate);
      workspaceSessionStore.setScope({ batchId: nextId, serviceDate: b.weekStartDate, weekStartDate: b.weekStartDate });
    }
    if (cached) {
      setData(cached);
      setLoadedScope(`mrx_recon_${nextId}_${nextDate}`);
      setIsLoading(false);
      setIsFetching(false);
    }
    serverStateCache.set('snapshot:mrx_reconciliation', { customerCode, batchId: nextId, serviceDate: nextDate, data: cached || null });
    setSearchParams((curr) => {
      const next = new URLSearchParams(curr);
      next.set('batchId', nextId);
      next.set('month', b.weekStartDate.slice(0, 7));
      if (b?.weekStartDate) next.set('date', b.weekStartDate);
      return next;
    }, { replace: true });
  };

  const handleSelectMonth = (month: string) => {
    if (!/^\d{4}-(0[1-9]|1[0-2])$/.test(month) || month === selectedMonth) return;
    clearExplicitBatchId();
    setSelectedMonth(month);
    setHasUserSwitchedScope(true);
    setHasBatchesLoaded(false);
    setIsLoading(activeReportTab === 'lines');
    setError(null);
    setBatchId('');
    setServiceDate(`${month}-01`);
    workspaceSessionStore.setScope({ batchId: '', serviceDate: `${month}-01` });
    setSearchParams(curr => {
      const next = new URLSearchParams(curr);
      next.delete('batchId');
      next.set('month', month);
      next.set('date', `${month}-01`);
      return next;
    }, { replace: true });
  };

  const handleSelectDate = (date: string) => {
    if (!batchId || !isIsoDate(date) || weekStartFor(date) !== selectedWeek || catalogLoading || catalogError) return;
    setError(null);
    const nextKey = `mrx_recon_${batchId}_${date}`;
    const entry = serverStateCache.get<ReconciliationBatchSummary>(nextKey);
    const cached = entry && !entry.isStale ? entry.data : undefined;
    if (cached) {
      setData(cached);
      setLoadedScope(nextKey);
    } else {
      setIsFetching(true);
    }
    workspaceSessionStore.setScope({ serviceDate: date });
    setSearchParams((curr) => {
      const next = new URLSearchParams(curr);
      next.set('date', date);
      next.set('month', selectedMonth);
      return next;
    });
    setServiceDate(date);
  };

  return { handleSelectCustomer, handleSelectBatch, handleSelectMonth, handleSelectDate };
}
