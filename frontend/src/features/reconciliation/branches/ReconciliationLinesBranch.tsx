import { useState, useMemo, type ReactNode } from 'react';
import { StateBoundary, type StateBoundaryProps } from '../../../components/workbench/StateBoundary';
import { DataGrid } from '../../../components/workbench/DataGrid';
import { ReconciliationLinesFilterToolbar, type LineStatusFilter } from '../ReconciliationLinesFilterToolbar';
import { ReconciliationDispositionModal } from '../ReconciliationDispositionModal';
import { ReconciliationLineDetailModal } from '../../../components/workbench/ReconciliationLineDetailModal';
import { useReconciliationColumns } from '../reconciliationColumns';
import type { ReconciliationLineItem } from '../../../api/mrxApi';
import { normalizeSearchText } from '../../../utils/search';

export interface ReconciliationLinesBranchProps {
  resolvedBatchId?: string;
  serviceDate?: string;
  bodyState: Omit<StateBoundaryProps, 'children'>;
  hasBatch: boolean;
  dayNavigation: ReactNode;
  lines: ReconciliationLineItem[];
  statusLabels: Record<string, string>;
  isCompleted?: boolean;
  onReloadData: () => void | Promise<void>;
  statusFilter: LineStatusFilter;
  onStatusFilterChange: (status: LineStatusFilter) => void;
}

export function ReconciliationLinesBranch({
  resolvedBatchId,
  serviceDate,
  bodyState,
  hasBatch,
  dayNavigation,
  lines,
  statusLabels,
  isCompleted = false,
  onReloadData,
  statusFilter,
  onStatusFilterChange,
}: ReconciliationLinesBranchProps) {
  const lineIdentity = (line: ReconciliationLineItem) => line.dailyLineId || line.id || line.materialCode;
  const scopeKey = resolvedBatchId !== undefined ? `${resolvedBatchId}:${serviceDate ?? ''}` : undefined;
  const [searchTerm, setSearchTerm] = useState('');
  const [isSearchOpen, setIsSearchOpen] = useState(false);
  const [localBatchId, setLocalBatchId] = useState(resolvedBatchId);
  const [localScopeKey, setLocalScopeKey] = useState(scopeKey);
  const [selectedDispositionKey, setSelectedDispositionKey] = useState<string | null>(null);
  const [bulkLineKeys, setBulkLineKeys] = useState<string[] | null>(null);
  const [inspectedDetailKey, setInspectedDetailKey] = useState<string | null>(null);
  if (resolvedBatchId !== undefined && resolvedBatchId !== localBatchId) {
    setLocalBatchId(resolvedBatchId);
    if (localBatchId !== undefined) {
      setSearchTerm('');
      setIsSearchOpen(false);
    }
  }
  if (scopeKey !== undefined && scopeKey !== localScopeKey) {
    setLocalScopeKey(scopeKey);
    if (localScopeKey !== undefined) {
      setSelectedDispositionKey(null);
      setBulkLineKeys(null);
      setInspectedDetailKey(null);
    }
  }
  const selectedDispositionLine = useMemo(
    () => (selectedDispositionKey ? lines.find((line) => lineIdentity(line) === selectedDispositionKey) ?? null : null),
    [lines, selectedDispositionKey]
  );
  const bulkLines = useMemo(() => {
    if (!bulkLineKeys) return null;
    const keySet = new Set(bulkLineKeys);
    const matched = lines.filter((line) => keySet.has(lineIdentity(line)));
    return matched.length > 0 ? matched : null;
  }, [lines, bulkLineKeys]);
  const inspectedDetailLine = useMemo(
    () => (inspectedDetailKey ? lines.find((line) => lineIdentity(line) === inspectedDetailKey) ?? null : null),
    [lines, inspectedDetailKey]
  );

  const needsReviewCount = useMemo(
    () => lines.filter((l) => l.status === 'NEEDS_REVIEW' && (l.dailyLineId ? (l.issuedRequiredDifference ?? 0) > 0 : (l.issuedRequiredDifference ?? 0) !== 0) && !l.disposition).length,
    [lines]
  );
  const disposedCount = useMemo(
    () => lines.filter((l) => Boolean(l.disposition)).length,
    [lines]
  );
  const matchedCount = useMemo(
    () => lines.filter((l) => l.status === 'MATCHED' && l.issuedRequiredDifference === 0).length,
    [lines]
  );

  const filteredLines = useMemo(() => {
    return lines.filter((line) => {
      if (statusFilter === 'NEEDS_REVIEW' && (line.status !== 'NEEDS_REVIEW' || (line.dailyLineId ? (line.issuedRequiredDifference ?? 0) <= 0 : (line.issuedRequiredDifference ?? 0) === 0) || Boolean(line.disposition))) {
        return false;
      }
      if (statusFilter === 'DISPOSED' && !line.disposition) return false;
      if (statusFilter === 'MATCHED' && (line.status !== 'MATCHED' || line.issuedRequiredDifference !== 0)) return false;
      if (searchTerm.trim()) {
        const query = normalizeSearchText(searchTerm);
        if (
          !normalizeSearchText(line.materialName).includes(query) &&
          !normalizeSearchText(line.materialCode).includes(query)
        ) {
          return false;
        }
      }
      return true;
    });
  }, [lines, statusFilter, searchTerm]);

  const columns = useReconciliationColumns({
    statusLabels,
    isCompleted,
    onSelectDispositionLine: (line) => {
      setBulkLineKeys(null);
      setSelectedDispositionKey(lineIdentity(line));
    },
    onSelectDetailLine: (line) => setInspectedDetailKey(lineIdentity(line)),
  });

  const isBlocked = Boolean(bodyState.isForbidden || bodyState.isModeConflict || bodyState.isConflict);
  const isPending = Boolean(bodyState.isPreviousData || bodyState.isLoading);

  return (
    <div className="flex-1 min-h-0 flex flex-col h-full bg-white">
      {hasBatch && !isBlocked && <ReconciliationLinesFilterToolbar
        isSearchOpen={isSearchOpen}
        onSearchOpenChange={setIsSearchOpen}
        isPending={isPending}
        dayNavigation={dayNavigation}
        searchTerm={searchTerm}
        onSearchChange={setSearchTerm}
        statusFilter={statusFilter}
        onStatusFilterChange={onStatusFilterChange}
        totalCount={lines.length}
        visibleCount={filteredLines.length}
        onClear={() => { setSearchTerm(''); onStatusFilterChange('ALL'); }}
        needsReviewCount={needsReviewCount}
        disposedCount={disposedCount}
        matchedCount={matchedCount}
        onBulkDisposition={
          needsReviewCount > 1 && !isPending
            ? () => {
                const unresolved = lines.filter(
                  (l) => l.status === 'NEEDS_REVIEW' && (l.dailyLineId ? (l.issuedRequiredDifference ?? 0) > 0 : (l.issuedRequiredDifference ?? 0) !== 0) && !l.disposition
                );
                if (unresolved.length > 0) {
                  setBulkLineKeys(unresolved.map(lineIdentity));
                  setSelectedDispositionKey(lineIdentity(unresolved[0]));
                }
              }
            : undefined
        }
      />}
      <StateBoundary {...bodyState}>
      <DataGrid
        data={filteredLines}
        columns={columns}
        keyExtractor={(row) => lineIdentity(row)}
        minWidth="min-w-[920px]"
        scrollLabel="Bảng dòng đối soát ngày"
        emptyMessage="Không có dòng đối soát nào phù hợp với bộ lọc."
      />
      </StateBoundary>

      <ReconciliationDispositionModal
        key={selectedDispositionKey ?? (bulkLines ? 'bulk' : 'empty')}
        selectedLine={selectedDispositionLine}
        selectedLines={bulkLines ?? undefined}
        isOpen={hasBatch && !isBlocked && !isPending && Boolean(selectedDispositionLine || bulkLines)}
        onClose={() => {
          setSelectedDispositionKey(null);
          setBulkLineKeys(null);
        }}
        onSaved={async () => {
          await onReloadData();
        }}
        isCompleted={isCompleted}
      />

      <ReconciliationLineDetailModal
        isOpen={hasBatch && !isBlocked && !isPending && Boolean(inspectedDetailLine)}
        onClose={() => setInspectedDetailKey(null)}
        line={inspectedDetailLine}
        isCompleted={isCompleted}
        statusLabels={statusLabels}
        onOpenDisposition={(line) => {
          setBulkLineKeys(null);
          setSelectedDispositionKey(lineIdentity(line));
        }}
      />
    </div>
  );
}
