import { subscribeMrxReads } from '../../api/mrxCacheInvalidation';
import { useState, useEffect, useCallback, useRef } from 'react';
import { ApiError } from '../../api/client';
import { serverStateCache } from '../../store/serverStateCache';
import { useAuth } from '../../store/useAuth';
import { useHistoricalScope } from '../../hooks/useHistoricalScope';
import { useSearchParams } from 'react-router-dom';
import { useDebouncedValue } from '../../hooks/useDebouncedValue';
import { AUDIT_PAGE_SIZE, reconciliationReportScope } from './reconciliationReportScope';
import {
  mrxApi,
  type MrxVarianceRegisterReport,
  type MrxTransactionHistoryReport,
  type MrxAuditTrailReport,
  type MrxCompletedRegisterReport,
  type MrxSourceChangePage,
} from '../../api/mrxApi';

export interface UseReconciliationReportsOptions {
  activeReportTab: 'lines' | 'variances' | 'transactions' | 'audit' | 'completed';
  batchId: string;
  auditSubTab?: 'warehouse' | 'source';
  isCatalogTransitioning?: boolean;
  auditBatchConfirmed?: boolean;
  customerScope?: string;
  batchOwnershipConfirmed?: boolean;
}

type ReportData = {
  variancesReport?: MrxVarianceRegisterReport;
  transactionsReport?: MrxTransactionHistoryReport;
  auditReport?: MrxAuditTrailReport;
  sourceReport?: MrxSourceChangePage;
  completedReport?: MrxCompletedRegisterReport;
};

type ReportState = { key: string; scope: string; tabScope: string; page: number; data: ReportData | null; error: Error | null; loading: boolean };

export function useReconciliationReports({ activeReportTab, batchId, auditSubTab = 'warehouse', isCatalogTransitioning = false, auditBatchConfirmed = false, customerScope = '', batchOwnershipConfirmed = true }: UseReconciliationReportsOptions) {
  const { user, operationalMode } = useAuth();
  const [params] = useSearchParams();
  const completedScope = useHistoricalScope('completed');
  const completedCustomer = params.get('completedCustomerId');
  const completedFilterKey = JSON.stringify({ ...(completedCustomer ? { customerId: completedCustomer } : {}), ...completedScope.range });
  const [completedPageState, setCompletedPageState] = useState({ key: completedFilterKey, page: 1 });
  const completedPage = completedPageState.key === completedFilterKey ? completedPageState.page : 1;
  const setCompletedPage = (page: number) => setCompletedPageState({ key: completedFilterKey, page });
  const auditTabKey = `${batchId}_${auditSubTab}`;
  const [auditSearchState, setAuditSearchState] = useState({ key: batchId, value: '' });
  const auditSearch = auditSearchState.key === batchId ? auditSearchState.value : '';
  const settledSearchState = useDebouncedValue(auditSearchState, 300);
  const settledSearch = auditSearch === '' ? '' : (settledSearchState.key === batchId ? settledSearchState.value : '');
  const auditScope = `${auditTabKey}_${settledSearch}`;
  const [auditPageState, setAuditPageState] = useState({ key: auditScope, page: 1 });
  const auditPage = auditPageState.key === auditScope ? auditPageState.page : 1;
  const [transactionPageState, setTransactionPageState] = useState({ batchId, page: 1 });
  const transactionPage = transactionPageState.batchId === batchId ? transactionPageState.page : 1;
  const auditing = activeReportTab === 'audit';
  const awaitingAuditBatch = auditing && Boolean(batchId) && !auditBatchConfirmed;
  const awaitingBatchOwnership = activeReportTab !== 'lines' && activeReportTab !== 'completed' && Boolean(batchId) && !batchOwnershipConfirmed;
  const enabled = activeReportTab !== 'lines' && !awaitingAuditBatch && !awaitingBatchOwnership && (activeReportTab === 'completed' || Boolean(batchId));
  const userModeScope = `mrx_report_${user?.userId}_${operationalMode}_`;
  const { tabScope: reportTabScope, reportScope } = reconciliationReportScope(userModeScope, activeReportTab, batchId, auditSubTab, settledSearch, completedFilterKey);
  const tabScope = activeReportTab === 'completed' ? reportTabScope : JSON.stringify([reportTabScope, customerScope]);
  const page = activeReportTab === 'transactions' ? transactionPage : activeReportTab === 'completed' ? completedPage : activeReportTab === 'audit' ? auditPage : 1;
  const cacheKey = `${reportScope}_${page}`;
  const warmEntry = enabled ? serverStateCache.get<ReportData>(cacheKey) : null;
  const [state, setState] = useState<ReportState | null>(() => {
    const warm = warmEntry?.data;
    return warm ? { key: cacheKey, scope: reportScope, tabScope, page, data: warm, error: null, loading: false } : null;
  });
  if (enabled && warmEntry && !warmEntry.isStale && state?.key !== cacheKey) {
    setState({ key: cacheKey, scope: reportScope, tabScope, page, data: warmEntry.data, error: null, loading: false });
  }
  const readController = useRef<AbortController | null>(null);

  const readReport = useCallback(async (force: boolean, signal: AbortSignal): Promise<ReportData> => {
    const cached = !force ? serverStateCache.get<ReportData>(cacheKey) : null;
    if (cached && !cached.isStale) return cached.data;
    if (activeReportTab === 'completed') {
      if (completedScope.error) throw new Error(completedScope.error);
      const scope = JSON.parse(completedFilterKey) as { customerId?: string; weekFrom?: string; weekTo?: string };
      return { completedReport: await mrxApi.getCompletedRegister(completedPage, 50, scope, signal) };
    }
    if (activeReportTab === 'variances') return { variancesReport: await mrxApi.getVarianceRegister(batchId, undefined, signal) };
    if (activeReportTab === 'transactions') return { transactionsReport: await mrxApi.getTransactionsHistory({ batchId, pageNumber: transactionPage, pageSize: 25 }, signal) };
    if (auditSubTab === 'source') return { sourceReport: await mrxApi.getSourceChangesPage(batchId, auditPage, AUDIT_PAGE_SIZE, settledSearch, signal) };
    return { auditReport: await mrxApi.getAuditTrail(batchId, auditPage, AUDIT_PAGE_SIZE, settledSearch, signal) };
  }, [cacheKey, activeReportTab, batchId, transactionPage, completedPage, auditPage, auditSubTab, completedFilterKey, completedScope.error, settledSearch]);

  const fetchReport = useCallback(async (force = false) => {
    if (!enabled) return;
    readController.current?.abort();
    const controller = new AbortController();
    readController.current = controller;
    try {
      const data = await readReport(force, controller.signal);
      if (controller.signal.aborted) return;
      if (serverStateCache.get<ReportData>(cacheKey)?.data !== data) serverStateCache.set(cacheKey, data);
      setState({ key: cacheKey, scope: reportScope, tabScope, page, data, error: null, loading: false });
    } catch (cause) {
      if (controller.signal.aborted) return;
      const blocking = cause instanceof ApiError && cause.status < 500;
      if (blocking) serverStateCache.delete(cacheKey);
      const cached = blocking ? null : serverStateCache.get<ReportData>(cacheKey)?.data ?? null;
      setState(previous => ({
        key: cacheKey, scope: reportScope, tabScope, page,
        data: blocking ? null : (previous?.key === cacheKey ? previous.data : null) ?? cached,
        error: cause instanceof Error ? cause : new Error('Không thể tải báo cáo đối soát.'), loading: false,
      }));
    } finally {
      if (readController.current === controller) readController.current = null;
    }
  }, [enabled, cacheKey, readReport, reportScope, tabScope, page]);

  useEffect(() => {
    let active = true;
    queueMicrotask(() => { if (active) void fetchReport(); });
    return () => {
      active = false;
      readController.current?.abort();
    };
  }, [fetchReport]);

  useEffect(() => {
    if (!enabled || operationalMode !== 'MATERIAL_RECONCILIATION') return;
    return subscribeMrxReads(() => { void fetchReport(true); });
  }, [enabled, fetchReport, operationalMode]);

  const current = state?.key === cacheKey ? state : null;
  const currentData = enabled ? current?.data ?? serverStateCache.get<ReportData>(cacheKey)?.data : null;
  const retainPrevious = enabled || (!auditing && isCatalogTransitioning);
  const previous = !currentData && !current?.error && state?.tabScope === tabScope && retainPrevious ? state : null;
  const data = enabled ? (currentData ?? previous?.data) : (isCatalogTransitioning ? previous?.data ?? null : null);
  return {
    variancesReport: data?.variancesReport ?? null,
    transactionsReport: data?.transactionsReport ?? null,
    transactionPage: previous?.page ?? transactionPage,
    setTransactionPage: (page: number) => setTransactionPageState({ batchId, page }),
    auditReport: data?.auditReport ?? null,
    auditPage: previous?.page ?? auditPage,
    setAuditPage: (page: number) => setAuditPageState({ key: auditScope, page }),
    auditSearch,
    setAuditSearch: (value: string) => setAuditSearchState({ key: batchId, value }),
    completedReport: data?.completedReport ?? null,
    completedPage: previous?.page ?? completedPage,
    setCompletedPage,
    sourceChanges: data?.sourceReport?.items ?? null,
    sourceTotalCount: data?.sourceReport?.totalCount,
    auditBatchConfirmed,
    isReportLoading: awaitingAuditBatch || awaitingBatchOwnership || (auditing && auditSearch !== settledSearch) ||
      (enabled && (current ? current.loading : !currentData)) || (activeReportTab !== 'lines' && activeReportTab !== 'completed' && isCatalogTransitioning),
    hasExactReport: Boolean(currentData),
    reportError: enabled ? current?.error ?? null : null,
    reloadReport: useCallback(() => {
      if (!enabled) return Promise.resolve();
      setState(previous => ({ key: cacheKey, scope: reportScope, tabScope, page,
        data: previous?.key === cacheKey ? previous.data : serverStateCache.get<ReportData>(cacheKey)?.data ?? null,
        error: previous?.key === cacheKey ? previous.error : null, loading: true }));
      return fetchReport(true);
    }, [enabled, cacheKey, fetchReport, reportScope, tabScope, page]),
  };
}
