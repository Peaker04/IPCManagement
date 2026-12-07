import { useEffect, useMemo, useState, useCallback, useRef } from 'react';
import { useSearchParams } from 'react-router-dom';
import { useAuth } from '../../../store/useAuth';
import { getCachedArray, serverStateCache } from '../../../store/serverStateCache';
import { workspaceSessionStore } from '../../../store/workspaceSessionStore';
import {
  mrxApi, mapBatchDtoToSummary, type MrxBatchSummary, type MrxBatchPage, type ReconciliationBatchSummary,
} from '../../../api/mrxApi';
import { ApiError } from '../../../api/client';
import { invalidateMrxCaches, subscribeMrxReads } from '../../../api/mrxCacheInvalidation';
import { businessMonthRange, isServiceDate, isIsoDate, todayInBusinessTimezone, weekStartFor } from '../../../utils/dates';
import { weeklyMenuApi } from '../../../api/weeklyMenuApi';
import type { CustomerOption } from '../../../types';
import { reconciliationReportScope } from '../reconciliationReportScope';
import type { LineStatusFilter } from '../ReconciliationLinesFilterToolbar';
import { useReconciliationReports } from '../useReconciliationReports';
import { belongsToCustomer, classifyReconciliationScopeError, useReconciliationScopeActions } from './reconciliationScopeActions';

interface ReconSnapshot {
  customerCode: string;
  batchId: string;
  serviceDate: string;
  data: ReconciliationBatchSummary | null;
}

export function useReconciliationWorkspace(auditSubTab: 'warehouse' | 'source' = 'warehouse') {
  const [searchParams, setSearchParams] = useSearchParams();
  const { hasRole, user, operationalMode } = useAuth();
  const isAdmin = hasRole('Admin') || hasRole('ADMIN');
  const sessionScope = workspaceSessionStore.getScope();
  const cachedCustomers = getCachedArray<CustomerOption>('catalog_customers');
  const snapshot =
    serverStateCache.get<ReconSnapshot>('snapshot:mrx_reconciliation')?.data ??
    serverStateCache.get<ReconSnapshot>('snapshot:reconciliation')?.data;

  const [customers, setCustomers] = useState<CustomerOption[]>(() => cachedCustomers ?? []);
  const urlCustomerParam = searchParams.get('customerId');
  const matchedInitialCustomer = urlCustomerParam
    ? (cachedCustomers ?? []).find((c) => c.customerCode === urlCustomerParam || c.customerId === urlCustomerParam)
    : undefined;
  const initialCode = matchedInitialCustomer?.customerCode || urlCustomerParam || sessionScope.customerCode || sessionScope.customerId
    || cachedCustomers?.[0]?.customerCode || '';
  const [rememberedCustomer, setCustomerCode] = useState(() => initialCode);
  const requestedCustomer = customers.find(c => c.customerId === urlCustomerParam || c.customerCode === urlCustomerParam)?.customerCode ?? urlCustomerParam;
  const customerCode = requestedCustomer ?? rememberedCustomer;
  const rawInitialDate = searchParams.get('date') || sessionScope.serviceDate || todayInBusinessTimezone();
  const initialDate = !searchParams.get('date') && !isServiceDate(rawInitialDate) ? weekStartFor(rawInitialDate) : rawInitialDate;
  const initialWeek = weekStartFor(initialDate);
  const urlMonth = searchParams.get('month');
  const initialMonth = urlMonth && /^\d{4}-(0[1-9]|1[0-2])$/.test(urlMonth) ? urlMonth : initialWeek.slice(0, 7);
  const [selectedMonth, setSelectedMonth] = useState(initialMonth);
  const initialCustomerId = (cachedCustomers ?? []).find((c) => c.customerCode === initialCode || c.customerId === initialCode)?.customerId;
  const cachedBatches = initialCustomerId ? getCachedArray<MrxBatchSummary>(`mrx_recon_month_batches_${initialCustomerId}_${initialMonth}`) : null;
  const [batches, setBatches] = useState<MrxBatchSummary[]>(() => cachedBatches ?? []);
  const [selectedWeek, setSelectedWeek] = useState(initialWeek);
  const catalogKey = JSON.stringify([customerCode, selectedMonth]);
  const [catalogState, setCatalogState] = useState<{ key: string; page: MrxBatchPage | null; error: Error | null } | null>(null);
  const [catalogRetry, setCatalogRetry] = useState(0);
  const catalogCurrent = catalogState?.key === catalogKey ? catalogState : null;
  const catalogError = catalogCurrent?.error;
  const catalogLoading = !catalogCurrent;

  const initialBatchId = searchParams.get('batchId') ||
    (!urlCustomerParam && (sessionScope.customerCode === initialCode || sessionScope.customerId === initialCode) && sessionScope.serviceDate && weekStartFor(sessionScope.serviceDate).slice(0, 7) === initialMonth ? sessionScope.batchId : '') || '';
  const [internalBatch, setInternalBatch] = useState(() => ({ customer: initialCode, id: initialBatchId }));
  const [internalDate, setServiceDate] = useState(() => initialDate);

  const linkedBatchId = searchParams.get('batchId');
  const [dismissedLinkedBatchId, setDismissedLinkedBatchId] = useState<string | null>(null);
  if (dismissedLinkedBatchId && !linkedBatchId) setDismissedLinkedBatchId(null);
  const effectiveLinkedBatchId = linkedBatchId && linkedBatchId !== dismissedLinkedBatchId ? linkedBatchId : '';
  const batchId = effectiveLinkedBatchId || (internalBatch.customer === customerCode ? internalBatch.id : '');
  const serviceDate = searchParams.get('date') || internalDate;
  const setBatchId = useCallback((id: string, customer = customerCode) => setInternalBatch({ customer, id }), [customerCode]);

  const batchIdRef = useRef(batchId);
  const customerCodeRef = useRef(customerCode);
  const linkedBatchIdRef = useRef(linkedBatchId);
  const explicitBatchIdRef = useRef(searchParams.get('batchId'));
  const setSearchParamsRef = useRef(setSearchParams);
  const serviceDateRef = useRef(serviceDate);
  const [resolvedLink, setResolvedLink] = useState('');
  const prefetchedKeyRef = useRef('');
  const requestedCustomerRef = useRef(requestedCustomer);
  const urlDate = searchParams.get('date');
  const [syncedUrlDate, setSyncedUrlDate] = useState(urlDate);
  const [syncedUrlMonth, setSyncedUrlMonth] = useState(urlMonth);
  if (urlMonth !== syncedUrlMonth || urlDate !== syncedUrlDate) {
    setSyncedUrlMonth(urlMonth);
    setSyncedUrlDate(urlDate);
    if (urlMonth && /^\d{4}-(0[1-9]|1[0-2])$/.test(urlMonth)) setSelectedMonth(urlMonth);
    else if (urlDate) setSelectedMonth(weekStartFor(urlDate).slice(0, 7));
    if (urlDate) setSelectedWeek(weekStartFor(urlDate));
  }

  const reconCacheKey = `mrx_recon_${batchId}_${serviceDate}`;
  const cachedReconEntry = batchId ? serverStateCache.get<ReconciliationBatchSummary>(reconCacheKey) : null;
  const warmReconEntry = cachedReconEntry && !cachedReconEntry.isStale ? cachedReconEntry : null;
  const initialReconCache = batchId
    ? (warmReconEntry?.data ??
       (snapshot?.batchId === batchId && snapshot.serviceDate === serviceDate ? snapshot.data : null))
    : null;

  const [storedData, setData] = useState<ReconciliationBatchSummary | null>(() => initialReconCache || null);
  const [loadedScope, setLoadedScope] = useState(() => initialReconCache ? reconCacheKey : '');
  const [hasBatchesLoaded, setHasBatchesLoaded] = useState(() => Boolean(initialReconCache));
  const [isLoading, setIsLoading] = useState(() => Boolean(!initialReconCache));
  const [isFetching, setIsFetching] = useState(() => Boolean(initialReconCache));
  const [error, setError] = useState<Error | null>(null);
  const [hasUserSwitchedScope, setHasUserSwitchedScope] = useState(false);
  if (batchId && cachedReconEntry && !cachedReconEntry.isStale && (loadedScope !== reconCacheKey || storedData !== cachedReconEntry.data)) {
    setData(cachedReconEntry.data);
    setLoadedScope(reconCacheKey);
    setError(null);
    setIsLoading(false);
    setIsFetching(false);
  }
  const isSameBatchDateSwitch = Boolean(batchId && storedData?.batchId === batchId && loadedScope !== reconCacheKey);
  const isTransitioningScope = !batchId
    ? (!hasBatchesLoaded || isLoading)
    : (loadedScope !== reconCacheKey || storedData?.batchId !== batchId);
  const scopedData = storedData && ((!requestedCustomer && linkedBatchId === storedData.batchId) ||
    belongsToCustomer(storedData, customerCode)) ? storedData : null;
  const data = scopedData?.batchId === batchId
    ? scopedData
    : (scopedData && hasUserSwitchedScope && isTransitioningScope && !error ? scopedData : null);
  const isPreviousData = Boolean(data && (isSameBatchDateSwitch || (hasUserSwitchedScope && isTransitioningScope)));
  const hasHydratedData = Boolean(data);
  const isBootstrapping = !hasHydratedData && (!hasBatchesLoaded || (customers.length === 0 && !cachedCustomers));
  const retryCatalog = () => { setError(null); setCatalogState(null); setCatalogRetry(value => value + 1); };
  const [mutationError, setMutationError] = useState<Error | null>(null);
  const [isCompleteOpen, setIsCompleteOpen] = useState(false);
  const [isSubmitting, setIsSubmitting] = useState(false);

  const viewParam = searchParams.get('view');
  const activeReportTab: 'lines' | 'variances' | 'transactions' | 'audit' | 'completed' =
    viewParam === 'variances' || viewParam === 'transactions' || viewParam === 'audit' || viewParam === 'completed'
      ? viewParam
      : 'lines';
  const hasUserSwitchedScopeRef = useRef(hasUserSwitchedScope);
  const activeReportTabRef = useRef(activeReportTab);
  const userIdRef = useRef(user?.userId);
  const operationalModeRef = useRef(operationalMode);
  useEffect(() => {
    batchIdRef.current = batchId; customerCodeRef.current = customerCode; linkedBatchIdRef.current = linkedBatchId;
    explicitBatchIdRef.current = effectiveLinkedBatchId || null; setSearchParamsRef.current = setSearchParams;
    serviceDateRef.current = serviceDate; requestedCustomerRef.current = requestedCustomer;
    hasUserSwitchedScopeRef.current = hasUserSwitchedScope; activeReportTabRef.current = activeReportTab;
    userIdRef.current = user?.userId; operationalModeRef.current = operationalMode;
  }, [batchId, linkedBatchId, effectiveLinkedBatchId, serviceDate, customerCode, requestedCustomer, searchParams, setSearchParams, hasUserSwitchedScope, activeReportTab, user?.userId, operationalMode]);

  const [isDishesModalOpen, setIsDishesModalOpen] = useState(false);
  const [lineStatusState, setLineStatusState] = useState<{ batchId: string; filter: LineStatusFilter }>({
    batchId,
    filter: 'ALL',
  });
  const lineStatusFilter: LineStatusFilter = lineStatusState.batchId === batchId ? lineStatusState.filter : 'ALL';
  const setLineStatusFilter = useCallback(
    (filter: LineStatusFilter) => setLineStatusState({ batchId, filter }),
    [batchId]
  );
  const [isRefreshing, setIsRefreshing] = useState(false);

  const batchInCatalog = Boolean(catalogCurrent?.page?.items.some(batch => batch.batchId === batchId));
  const reportBatchConfirmed = batchInCatalog || Boolean(scopedData?.batchId === batchId && resolvedLink === batchId);
  const reports = useReconciliationReports({
    activeReportTab,
    batchId,
    auditSubTab,
    customerScope: customerCode,
    batchOwnershipConfirmed: !requestedCustomer || reportBatchConfirmed,
    isCatalogTransitioning: !hasBatchesLoaded || catalogLoading || Boolean(catalogError) || (activeReportTab === 'lines' && isLoading),
    auditBatchConfirmed: !catalogLoading && !catalogError && Boolean(
      batchInCatalog ||
      (data?.batchId === batchId && data.customerCode === customerCode && data.weekStartDate?.slice(0, 7) === selectedMonth),
    ),
  });

  const needsReviewCount = useMemo(
    () => (data?.otherDaysNeedsReviewCount ?? 0) + (data?.lines ?? []).filter((l) => (l.dailyLineId ? (l.issuedRequiredDifference ?? 0) > 0 : (l.issuedRequiredDifference ?? 0) !== 0) && !l.disposition).length,
    [data]
  );

  const lineReadSequence = useRef(0);
  const loadData = useCallback(async (id = batchId, date = serviceDate, forceRefresh = false) => {
    if (!id) {
      setData(null);
      setIsLoading(false);
      return;
    }
    const sequence = ++lineReadSequence.current;
    const isCurrent = () => sequence === lineReadSequence.current && id === batchIdRef.current && date === serviceDateRef.current;
    const key = `mrx_recon_${id}_${date}`;
    const cached = !forceRefresh ? serverStateCache.get<ReconciliationBatchSummary>(key) : null;
    if ((cached && !cached.isStale) || data) setIsFetching(true); else setIsLoading(true);
    setError(null);
    try {
      const summary = await mrxApi.getBatchSummary(id, date, forceRefresh);
      if (!isCurrent() || !belongsToCustomer(summary, requestedCustomerRef.current ?? '')) return;
      setData(summary);
      setLoadedScope(key);
      serverStateCache.set(key, summary);
      serverStateCache.set('snapshot:mrx_reconciliation', { customerCode, batchId: id, serviceDate: date, data: summary });
      const dateAllowed = isServiceDate(date) || summary.historicalDates?.includes(date);
      if (summary.weekStartDate && (weekStartFor(date) !== summary.weekStartDate || !dateAllowed)) {
        const snappedKey = `mrx_recon_${id}_${summary.weekStartDate}`;
        setLoadedScope(snappedKey);
        serverStateCache.set(snappedKey, summary);
        setServiceDate(summary.weekStartDate);
        workspaceSessionStore.setScope({ batchId: id, serviceDate: summary.weekStartDate, weekStartDate: summary.weekStartDate });
      }
    } catch (cause: unknown) {
      if (isCurrent()) {
        setError(cause instanceof Error ? cause : new Error('Không thể tải lô đối soát nguyên liệu.'));
      }
    } finally {
      if (isCurrent()) {
        setIsLoading(false);
        setIsFetching(false);
      }
    }
  }, [batchId, customerCode, data, serviceDate, setServiceDate]);

  const handleRefresh = async () => {
    setIsRefreshing(true);
    try {
      serverStateCache.delete(`mrx_raw_batch_${batchId}`);
      serverStateCache.delete(`mrx_recon_${batchId}_${serviceDate}`);
      serverStateCache.delete('snapshot:mrx_reconciliation');
      serverStateCache.deletePrefix('mrx_report_');
      serverStateCache.invalidate('mrx_');
      if (!batchId || catalogError || (activeReportTab === 'audit' && error)) retryCatalog();
      else if (activeReportTab === 'lines') await loadData(batchId, serviceDate, true);
      else await reports.reloadReport();
    } finally {
      setIsRefreshing(false);
    }
  };

  useEffect(() => {
    let ignore = false;
    weeklyMenuApi.getCustomers().then((list) => {
      if (ignore) return;
      setCustomers(list);
      serverStateCache.set('catalog_customers', list);
      const currentKey = customerCodeRef.current;
      const matched = list.find((item) => item.customerCode === currentKey || item.customerId === currentKey);
      const resolvedCode = matched?.customerCode || currentKey || list[0]?.customerCode || '';
      setCustomerCode(resolvedCode);
      const c = matched ?? list.find((item) => item.customerCode === resolvedCode);
      if (c) workspaceSessionStore.setScope({ customerCode: resolvedCode, customerId: c.customerId, customerName: c.customerName });
    }).catch((cause: unknown) => {
      if (!ignore) setError(cause instanceof Error ? cause : new Error('Không thể tải danh sách khách hàng.'));
    });
    return () => { ignore = true; };
  }, []);

  const selectedCustomerId = customers.find((c) => c.customerCode === customerCode)?.customerId ?? '';
  useEffect(() => {
    if (!selectedCustomerId) return;
    const bKey = `mrx_recon_month_batches_${selectedCustomerId}_${selectedMonth}`;
    const controller = new AbortController();
    const { signal } = controller;
    mrxApi.getBatchPage({ customerId: selectedCustomerId, ...businessMonthRange(selectedMonth), pageSize: 5, pageNumber: 1 }, signal)
      .then(async (page) => {
        if (signal.aborted || customerCodeRef.current !== customerCode) return;
        const sortedItems = page.items;
        serverStateCache.set(bKey, sortedItems);
        const currentBatchId = batchIdRef.current;
        const isBatchInPage = sortedItems.some((b) => b.batchId === currentBatchId);
        if (isBatchInPage) {
          setBatches(sortedItems);
          setCatalogState({ key: catalogKey, page, error: null });
          setHasBatchesLoaded(true);
          if (activeReportTabRef.current !== 'lines') {
            setIsLoading(false);
            setIsFetching(false);
          }
          const currentBatch = sortedItems.find((b) => b.batchId === currentBatchId);
          if (currentBatch && currentBatch.weekStartDate && (weekStartFor(serviceDateRef.current) !== currentBatch.weekStartDate || !isIsoDate(serviceDateRef.current))) {
            setServiceDate(currentBatch.weekStartDate);
            workspaceSessionStore.setScope({ serviceDate: currentBatch.weekStartDate, weekStartDate: currentBatch.weekStartDate, batchId: currentBatch.batchId });
          }
          return;
        }
        // An explicit batch link owns scope; a remembered customer's page cannot replace it.
        if (currentBatchId && (explicitBatchIdRef.current === currentBatchId || workspaceSessionStore.getScope().batchId === currentBatchId)) {
          setBatches(sortedItems);
          setCatalogState({ key: catalogKey, page, error: null });
          setHasBatchesLoaded(true);
          if (activeReportTabRef.current !== 'lines') {
            setIsLoading(false);
            setIsFetching(false);
          }
          return;
        }
        const selectedBatch = sortedItems[0];
        const matchedByWeek = selectedBatch?.weekStartDate === weekStartFor(serviceDateRef.current);
        const selected = selectedBatch?.batchId || '';
        const nextServiceDate = selectedBatch?.weekStartDate
          ? (matchedByWeek && isIsoDate(serviceDateRef.current)
              ? serviceDateRef.current
              : selectedBatch.weekStartDate)
          : serviceDateRef.current;
        let prefetchedSummary: ReconciliationBatchSummary | null = null;
        let prefetchedError: Error | null = null;
        if (selected && hasUserSwitchedScopeRef.current && activeReportTabRef.current === 'lines') {
          try {
            prefetchedSummary = await mrxApi.getBatchSummary(selected, nextServiceDate);
          } catch (err: unknown) {
            prefetchedError = err instanceof Error ? err : new Error('Không thể tải lô đối soát nguyên liệu.');
          }
          if (signal.aborted || customerCodeRef.current !== customerCode) return;
        } else if (
          selected &&
          hasUserSwitchedScopeRef.current &&
          (activeReportTabRef.current === 'variances' || activeReportTabRef.current === 'transactions')
        ) {
          const reportTab = activeReportTabRef.current;
          const { reportScope } = reconciliationReportScope(`mrx_report_${userIdRef.current}_${operationalModeRef.current}_`, reportTab, selected);
          const reportCacheKey = `${reportScope}_1`;
          const reportCached = serverStateCache.get(reportCacheKey);
          if (!reportCached || reportCached.isStale) {
            try {
              const report = reportTab === 'variances'
                ? { variancesReport: await mrxApi.getVarianceRegister(selected, undefined, signal) }
                : { transactionsReport: await mrxApi.getTransactionsHistory({ batchId: selected, pageNumber: 1, pageSize: 25 }, signal) };
              signal.throwIfAborted();
              serverStateCache.set(reportCacheKey, report);
            } catch {
              // Let useReconciliationReports surface report fetch errors
            }
          }
          if (signal.aborted || customerCodeRef.current !== customerCode) return;
        }
        setBatches(sortedItems);
        setCatalogState({ key: catalogKey, page, error: null });
        setHasBatchesLoaded(true);
        setBatchId(selected);
        if (!selected) {
          setData(null);
          setLoadedScope('');
          setIsLoading(false);
          setIsFetching(false);
          workspaceSessionStore.setScope({ batchId: '' });
        } else {
          let effectiveDate = nextServiceDate;
          if (prefetchedSummary) {
            const nextKey = `mrx_recon_${selected}_${nextServiceDate}`;
            if (prefetchedSummary.weekStartDate && (weekStartFor(nextServiceDate) !== prefetchedSummary.weekStartDate || !isServiceDate(nextServiceDate))) {
              effectiveDate = prefetchedSummary.weekStartDate;
            }
            const effectiveKey = `mrx_recon_${selected}_${effectiveDate}`;
            prefetchedKeyRef.current = effectiveKey;
            setData(prefetchedSummary);
            setLoadedScope(effectiveKey);
            setError(null);
            setIsLoading(false);
            setIsFetching(false);
            serverStateCache.set(nextKey, prefetchedSummary);
            serverStateCache.set(effectiveKey, prefetchedSummary);
            serverStateCache.set('snapshot:mrx_reconciliation', { customerCode: prefetchedSummary.customerCode || customerCodeRef.current, batchId: selected, serviceDate: effectiveDate, data: prefetchedSummary });
          } else if (prefetchedError) {
            prefetchedKeyRef.current = `mrx_recon_${selected}_${nextServiceDate}`;
            setError(prefetchedError);
            setIsLoading(false);
            setIsFetching(false);
          } else if (activeReportTabRef.current !== 'lines') {
            setIsLoading(false);
            setIsFetching(false);
          }
          if (selectedBatch?.weekStartDate) {
            setSelectedWeek(selectedBatch.weekStartDate);
            setServiceDate(effectiveDate);
            workspaceSessionStore.setScope({
              batchId: selected,
              serviceDate: effectiveDate,
              weekStartDate: selectedBatch.weekStartDate,
            });
          }
        }
        setSearchParamsRef.current((curr) => {
          const next = new URLSearchParams(curr);
          if (requestedCustomerRef.current) next.set('customerId', selectedCustomerId);
          next.set('month', selectedMonth);
          if (selected) {
            next.set('batchId', selected);
            const selectedWeek = selectedBatch?.weekStartDate;
            if (selectedWeek && weekStartFor(serviceDateRef.current) !== selectedWeek) next.set('date', selectedWeek);
          } else next.delete('batchId');
          return next;
        }, { replace: true });
      })
      .catch((cause: unknown) => {
        if (!signal.aborted) {
          setHasBatchesLoaded(true);
          const failure = cause instanceof Error ? cause : new Error('Không thể tải danh sách lô đối soát.');
          setCatalogState({ key: catalogKey, page: null, error: failure });
          setIsLoading(false); setIsFetching(false);
        }
      });
    return () => controller.abort();
  }, [customerCode, selectedCustomerId, setBatchId, setServiceDate, selectedMonth, catalogKey, catalogRetry]);

  const needsLinkedMetadata = activeReportTab !== 'lines' && Boolean(batchId && (linkedBatchId || activeReportTab === 'audit') && resolvedLink !== batchId &&
    hasBatchesLoaded && !catalogLoading && !catalogError && !batches.some(item => item.batchId === batchId));
  const lastValidatedBatchRef = useRef('');
  const [lineRefreshRevision, setLineRefreshRevision] = useState(0);
  const lastLineRefreshRef = useRef(0);
  useEffect(() => {
    if (operationalMode !== 'MATERIAL_RECONCILIATION' || !batchId || activeReportTab !== 'lines') return;
    return subscribeMrxReads(() => {
      lineReadSequence.current += 1;
      setLineRefreshRevision(value => value + 1);
    });
  }, [operationalMode, batchId, activeReportTab]);
  useEffect(() => {
    if (!batchId) return;
    if (activeReportTab !== 'lines' && !needsLinkedMetadata) return;
    const key = `mrx_recon_${batchId}_${serviceDate}`;
    const refreshRequested = lastLineRefreshRef.current !== lineRefreshRevision;
    lastLineRefreshRef.current = lineRefreshRevision;
    if (!refreshRequested && prefetchedKeyRef.current === key) {
      prefetchedKeyRef.current = '';
      return;
    }
    let ignore = false;
    const sequence = ++lineReadSequence.current;
    const isCurrent = () => !ignore && sequence === lineReadSequence.current;
    const needsFreshBatch = refreshRequested || lastValidatedBatchRef.current !== batchId;
    lastValidatedBatchRef.current = batchId;
    if (needsFreshBatch) setIsFetching(true);
    mrxApi.getBatchSummary(batchId, serviceDate, needsFreshBatch)
      .then((result) => {
        if (isCurrent()) {
          const desiredCustomer = requestedCustomerRef.current;
          if (desiredCustomer && !belongsToCustomer(result, desiredCustomer)) {
            batchIdRef.current = '';
            explicitBatchIdRef.current = null;
            setBatchId('');
            setData(null);
            setLoadedScope('');
            setHasBatchesLoaded(false);
            setIsFetching(false);
            setIsLoading(activeReportTab === 'lines');
            setCatalogState(null);
            setCatalogRetry(value => value + 1);
            workspaceSessionStore.setScope({ batchId: '' });
            setSearchParamsRef.current(curr => {
              const next = new URLSearchParams(curr);
              if (next.get('batchId') === batchId) next.delete('batchId');
              return next;
            }, { replace: true });
            return;
          }
          if (activeReportTab === 'audit' && (result.batchId !== batchId || !result.weekStartDate || !result.customerCode || result.customerCode === '—')) {
            throw new Error('Không thể xác nhận thông tin lô đã chọn.');
          }
          setResolvedLink(batchId);
          const resolvedDate = result.weekStartDate && (weekStartFor(serviceDate) !== result.weekStartDate || (!isServiceDate(serviceDate) && !result.historicalDates?.includes(serviceDate))) ? result.weekStartDate : serviceDate;
          const resolvedKey = `mrx_recon_${batchId}_${resolvedDate}`;
          setData(result);
          setLoadedScope(resolvedKey);
          setError(null);
          if (!desiredCustomer && !hasUserSwitchedScopeRef.current && result.batchId === batchId && result.customerCode) {
            customerCodeRef.current = result.customerCode;
            setCustomerCode(result.customerCode);
          }
          if (result.weekStartDate) setSelectedWeek(result.weekStartDate);
          if (resolvedDate !== serviceDate || result.weekStartDate) {
            setServiceDate(resolvedDate);
            setSearchParamsRef.current(curr => {
              const urlCust = curr.get('customerId');
              if (urlCust && !belongsToCustomer(result, urlCust)) return curr;
              const next = new URLSearchParams(curr);
              next.set('batchId', batchId); next.set('date', resolvedDate);
              if (activeReportTab === 'audit' && result.customerId) next.set('customerId', result.customerId);
              if (result.weekStartDate) next.set('month', result.weekStartDate.slice(0, 7));
              return next;
            }, { replace: true });
          }
          workspaceSessionStore.setScope({ batchId, serviceDate: resolvedDate, weekStartDate: result.weekStartDate || weekStartFor(resolvedDate) });
          serverStateCache.set(resolvedKey, result);
          serverStateCache.set('snapshot:mrx_reconciliation', { customerCode: result.customerCode || customerCodeRef.current, batchId, serviceDate: resolvedDate, data: result });
        }
      })
      .catch((cause: unknown) => {
        if (isCurrent()) {
          setError(cause instanceof Error ? cause : new Error('Không thể tải lô đối soát nguyên liệu.'));
        }
      })
      .finally(() => {
        if (isCurrent()) {
          setIsLoading(false);
          setIsFetching(false);
        }
      });
    return () => { ignore = true; };
  }, [batchId, serviceDate, requestedCustomer, setBatchId, setServiceDate, activeReportTab, needsLinkedMetadata, lineRefreshRevision]);

  const canComplete = !catalogLoading && !catalogError && !error && !isLoading && !isFetching && !isPreviousData && data?.batchId === batchId && data.status === 'IN_PROGRESS' && data.canComplete === true;

  const handleComplete = async () => {
    if (!data || !canComplete) return;
    setIsSubmitting(true);
    setMutationError(null);
    try {
      const completed = await mrxApi.completeBatch(data.batchId, data.version);
      const summary = mapBatchDtoToSummary(completed, serviceDate);
      setData(summary);
      setBatches((current) => {
        const next = current.map((item) =>
          item.batchId === completed.batchId
            ? { ...item, status: completed.status, version: completed.version }
            : item
        );
        const customerId = customers.find((c) => c.customerCode === customerCode)?.customerId || completed.customerId;
        if (customerId) {
          serverStateCache.set(`mrx_recon_month_batches_${customerId}_${selectedMonth}`, next);
        }
        return next;
      });
      serverStateCache.set(`mrx_raw_batch_${completed.batchId}`, completed);
      serverStateCache.set(`mrx_recon_${completed.batchId}_${serviceDate}`, summary);
      serverStateCache.set('snapshot:mrx_reconciliation', { customerCode, batchId: completed.batchId, serviceDate, data: summary });
      setMutationError(null);
      setIsCompleteOpen(false);
    } catch (cause: unknown) {
      setIsCompleteOpen(false);
      setMutationError(cause instanceof Error ? cause : new Error('Không thể hoàn tất lô đối soát.'));
      if (cause instanceof ApiError && cause.status === 409) invalidateMrxCaches();
    } finally {
      setIsSubmitting(false);
    }
  };

  const { isForbidden, isModeConflict, isConflict, displayedError } = classifyReconciliationScopeError(error ?? catalogError);

  const clearExplicitBatchId = useCallback(() => {
    explicitBatchIdRef.current = null;
    batchIdRef.current = '';
    setDismissedLinkedBatchId(linkedBatchIdRef.current || null);
  }, []);
  const { handleSelectCustomer, handleSelectBatch, handleSelectMonth, handleSelectDate } = useReconciliationScopeActions({
    customers, customerCode, selectedMonth, selectedWeek, serviceDate, batchId, activeReportTab,
    catalogLoading, catalogError, clearExplicitBatchId, setHasUserSwitchedScope, setError,
    setLineStatusFilter, setCustomerCode, setBatches, setHasBatchesLoaded, setIsLoading,
    setIsFetching, setBatchId, setServiceDate, setData, setLoadedScope, setSearchParams,
    setSelectedWeek, setSelectedMonth,
  });

  return {
    isAdmin,
    customerCode,
    customers,
    batches: batches.filter(batch => belongsToCustomer(batch, customerCode)),
    selectedWeek,
    selectedMonth,
    handleSelectMonth,
    catalogInfo: catalogCurrent?.page,
    catalogLoading,
    catalogError,
    retryCatalog,
    batchId,
    serviceDate,
    data,
    isPreviousData,
    isLoading: isLoading || Boolean(batchId && !data && !error),
    isFetching,
    error,
    displayedError,
    mutationError,
    setMutationError,
    isForbidden,
    isModeConflict,
    isConflict,
    isBootstrapping,
    hasHydratedData,
    hasBatchesLoaded,
    canComplete,
    needsReviewCount,
    activeReportTab,
    isCompleteOpen,
    setIsCompleteOpen,
    isDishesModalOpen,
    setIsDishesModalOpen,
    isSubmitting,
    lineStatusFilter,
    setLineStatusFilter,
    isRefreshing,
    handleRefresh,
    handleComplete,
    handleSelectCustomer,
    handleSelectBatch,
    handleSelectDate,
    loadData,
    reports,
  };
}
