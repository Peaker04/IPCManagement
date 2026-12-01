import { useEffect, useId, useRef, useState, type FormEvent } from 'react';
import { adminApi, type IngredientItem, type MrxSupplierGroup, type MrxSupplierGroupChange, type PagedResult } from '../../../api/adminApi';
import { ApiError } from '../../../api/client';
import { Button } from '../../../components/ui/button';
import { InlineBanner } from '../../../components/ui/inline-banner';
import { Modal } from '../../../components/ui/modal';
import { Select } from '../../../components/ui/select';
import { formatVietnameseDateTime } from '../../../utils/dates';

interface MrxSupplierGroupDialogProps {
  ingredient: IngredientItem & { mrxSupplierGroup: MrxSupplierGroup };
  onClose: (refresh?: boolean) => void;
  onSaved: (verified: IngredientItem) => void;
}

export function MrxSupplierGroupDialog({ ingredient, onClose, onSaved }: MrxSupplierGroupDialogProps) {
  const formId = useId();
  const historyId = useId();
  const [current, setCurrent] = useState(ingredient.mrxSupplierGroup);
  const [draft, setDraft] = useState(current.code ?? '');
  const [groups, setGroups] = useState<MrxSupplierGroup[] | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [request, setRequest] = useState(0);
  const [error, setError] = useState<{ message: string; stale: boolean } | null>(null);
  const [busy, setBusy] = useState<'save' | 'reload' | 'verify' | null>(null);
  const [savedTarget, setSavedTarget] = useState<{ code: string | null } | null>(null);
  const [verificationFailed, setVerificationFailed] = useState(false);
  const [historyOpen, setHistoryOpen] = useState(false);
  const [historyPage, setHistoryPage] = useState(1);
  const [historyRetry, setHistoryRetry] = useState(0);
  const [history, setHistory] = useState<PagedResult<MrxSupplierGroupChange> | 'error' | 'denied' | null>(null);
  const inFlight = useRef(false);
  const dirty = (draft || null) !== current.code;

  useEffect(() => {
    const controller = new AbortController();
    void adminApi.getMrxSupplierGroups(controller.signal).then(available => {
      if (controller.signal.aborted) return;
      if (!available.length) {
        setLoadError('Danh sách nhóm NCC chưa có dữ liệu.');
        return;
      }
      setGroups(available);
    }).catch(() => {
      if (!controller.signal.aborted) setLoadError('Không tải được danh sách nhóm NCC.');
    });
    return () => controller.abort();
  }, [request]);

  useEffect(() => {
    if (!historyOpen) return;
    const controller = new AbortController();
    void adminApi.getMrxSupplierGroupHistory(ingredient.ingredientId, historyPage, controller.signal).then(result => {
      if (!controller.signal.aborted) setHistory(result);
    }).catch(cause => {
      if (!controller.signal.aborted) setHistory(cause instanceof ApiError && cause.status === 403 ? 'denied' : 'error');
    });
    return () => controller.abort();
  }, [historyOpen, historyPage, historyRetry, ingredient.ingredientId]);

  const refreshOpenHistory = () => {
    if (!historyOpen) return;
    setHistory(null);
    setHistoryPage(1);
    setHistoryRetry(count => count + 1);
  };

  const checkSavedGroup = async (expected: { code: string | null }) => {
    setBusy('verify');
    setVerificationFailed(false);
    try {
      const latest = await adminApi.getIngredient(ingredient.ingredientId);
      if (latest.ingredientId !== ingredient.ingredientId || !latest.isActive || !latest.mrxSupplierGroup) {
        setVerificationFailed(true);
        return;
      }
      setSavedTarget(null);
      if (latest.mrxSupplierGroup.code === expected.code) {
        onSaved(latest);
      } else {
        setCurrent(latest.mrxSupplierGroup);
        setError({ message: `Nhóm trên máy chủ hiện là ${latest.mrxSupplierGroup.label}. Xem lại trước khi lưu.`, stale: true });
        refreshOpenHistory();
      }
    } catch {
      setVerificationFailed(true);
    }
  };

  const retryVerification = async () => {
    if (!savedTarget || inFlight.current) return;
    inFlight.current = true;
    try { await checkSavedGroup(savedTarget); }
    finally { inFlight.current = false; setBusy(null); }
  };

  const reloadGroup = async () => {
    if (inFlight.current) return;
    inFlight.current = true;
    setBusy('reload');
    try {
      const latest = await adminApi.getIngredient(ingredient.ingredientId);
      if (!latest.isActive || !latest.mrxSupplierGroup) {
        setError({ message: 'Nguyên liệu hoặc chế độ đã thay đổi. Đóng hộp thoại và tải lại danh mục.', stale: true });
        return;
      }
      setCurrent(latest.mrxSupplierGroup);
      setError(null);
      refreshOpenHistory();
    } catch {
      setError({ message: 'Không tải được nhóm hiện tại. Lựa chọn của bạn vẫn được giữ.', stale: true });
    } finally {
      inFlight.current = false;
      setBusy(null);
    }
  };

  const save = async (event: FormEvent) => {
    event.preventDefault();
    if (inFlight.current || !dirty || !groups || error?.stale || savedTarget) return;
    inFlight.current = true;
    setBusy('save');
    setError(null);
    try {
      const target = { code: draft || null };
      await adminApi.updateMrxSupplierGroup(ingredient.ingredientId, { expectedCode: current.code, ...target });
      setSavedTarget(target);
      await checkSavedGroup(target);
    } catch (cause) {
      setError({
        message: cause instanceof ApiError ? cause.message : 'Không xác định được kết quả lưu. Có thể thử lại cùng lựa chọn.',
        stale: cause instanceof ApiError && cause.status === 409,
      });
    } finally {
      inFlight.current = false;
      setBusy(null);
    }
  };

  return (
    <Modal isOpen onClose={() => onClose(Boolean(savedTarget))} closeDisabled={busy === 'save' || busy === 'verify'} isDirty={!savedTarget && dirty}
      title="Đổi nhóm NCC" description={`${ingredient.ingredientName} · ${ingredient.ingredientCode}`}
      footer={requestClose => <>
        <Button variant="outline" onClick={requestClose} disabled={busy === 'save' || busy === 'verify'}>{savedTarget ? 'Đóng' : 'Hủy'}</Button>
        <Button type="submit" form={formId} loading={busy === 'save'}
          disabled={Boolean(busy || !dirty || !groups || error?.stale || savedTarget)}>Lưu nhóm</Button>
      </>}>
      <form id={formId} onSubmit={save} className="space-y-3">
        {loadError && <InlineBanner variant="error" actionLabel="Thử lại" onAction={() => {
          setLoadError(null);
          setRequest(value => value + 1);
        }}>{loadError}</InlineBanner>}
        {!groups && !loadError && <p role="status" className="text-sm">Đang tải nhóm NCC…</p>}
        {busy === 'verify' && <p role="status" className="text-sm">Đang xác minh nhóm trên máy chủ…</p>}
        {savedTarget && verificationFailed && <InlineBanner variant="warning" title="Đã lưu, chưa xác minh được"
          actionLabel="Kiểm tra lại" onAction={() => void retryVerification()}>
          Tải lại nhóm hiện tại để xác nhận thay đổi đã được lưu.
        </InlineBanner>}
        {error && <InlineBanner variant={error.stale ? 'conflict' : 'error'} title={error.stale ? 'Nhóm hiện tại đã thay đổi' : 'Không lưu được nhóm'}
          actionLabel={error.stale ? 'Tải lại nhóm' : undefined}
          onAction={error.stale ? () => void reloadGroup() : undefined}
          isActionLoading={busy === 'reload'}>{error.message}</InlineBanner>}
        <label className="block space-y-1 text-sm font-medium">
          Nhóm NCC
          <Select value={draft} onChange={event => setDraft(event.target.value)}
            disabled={!groups || Boolean(busy || savedTarget)} options={[
              { value: '', label: 'Chưa phân nhóm' },
              ...(groups ?? []).flatMap(group => group.code === null ? [] : [{ value: group.code, label: group.label }]),
            ]} />
        </label>
        {dirty && <p className="text-sm">Nhóm hiện tại {current.label}</p>}
      </form>
      <div className="mt-4 space-y-2 border-t border-border pt-3">
        <Button type="button" variant="outline" size="sm" aria-expanded={historyOpen} aria-controls={historyId}
          onClick={() => { setHistory(null); setHistoryOpen(open => !open); }}>
          Lịch sử đổi nhóm
        </Button>
        <section id={historyId} hidden={!historyOpen} aria-label="Lịch sử đổi nhóm NCC" className="space-y-2">
          {historyOpen && history === null && <p role="status">Đang tải lịch sử…</p>}
          {history === 'denied' && <InlineBanner variant="warning" title="Bạn không có quyền xem lịch sử." />}
          {history === 'error' && <InlineBanner variant="error" title="Không tải được lịch sử"
            actionLabel="Thử lại" onAction={() => { setHistory(null); setHistoryRetry(count => count + 1); }} />}
          {history && typeof history !== 'string' && <>
            {history.totalCount === 0 && <p>Chưa có lần đổi nhóm nào.</p>}
            <ul className="divide-y divide-border">
              {history.items.map(change => <li key={change.auditId} className="min-h-9 py-2">
                <p>{change.previousGroupLabel} <span className="text-muted-foreground">sang</span> <strong>{change.newGroupLabel}</strong></p>
                <p className="flex flex-wrap gap-x-2 text-muted-foreground">
                  <span>{change.changedByName}</span>
                  <time dateTime={change.changedAt}>{formatVietnameseDateTime(change.changedAt)}</time>
                </p>
              </li>)}
            </ul>
            {(history.hasPrev || history.hasNext) && <div className="flex flex-wrap items-center gap-2">
              <Button type="button" variant="outline" size="sm" disabled={!history.hasPrev}
                onClick={() => { setHistory(null); setHistoryPage(page => page - 1); }}>Trang trước</Button>
              <span>Trang {history.pageNumber}/{history.totalPages}</span>
              <Button type="button" variant="outline" size="sm" disabled={!history.hasNext}
                onClick={() => { setHistory(null); setHistoryPage(page => page + 1); }}>Trang sau</Button>
            </div>}
          </>}
        </section>
      </div>
    </Modal>
  );
}
