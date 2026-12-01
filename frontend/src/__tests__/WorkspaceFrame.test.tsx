import { describe, it, expect, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import { WorkspaceFrame } from '../components/workbench/WorkspaceFrame';
import { LocalizedBoundary } from '../components/workbench/LocalizedBoundary';
import { ApiError } from '../api/client';

describe('WorkspaceFrame and LocalizedBoundary', () => {
  it('keeps report data visible and locks retry until the pending request settles', () => {
    const boundary = (pending: boolean) => <LocalizedBoundary error="offline" hasExistingData onRetry={() => {}} retryPending={pending}><div>Existing report</div></LocalizedBoundary>;
    const { rerender } = render(boundary(true));
    expect(screen.getByRole('button', { name: 'Đang xử lý...' })).toBeDisabled();
    expect(screen.getByText('Existing report')).toBeVisible();
    rerender(boundary(false));
    expect(screen.getByRole('button', { name: 'Thử lại' })).toBeEnabled();
  });
  it('renders frame header and body independently', () => {
    render(
      <WorkspaceFrame.Root>
        <WorkspaceFrame.Header>
          <h1>Test Workspace Title</h1>
          <div>Context Selectors</div>
        </WorkspaceFrame.Header>
        <WorkspaceFrame.Body>
          <div data-testid="body-content">Canvas Content</div>
        </WorkspaceFrame.Body>
      </WorkspaceFrame.Root>
    );

    expect(screen.getByText('Test Workspace Title')).toBeInTheDocument();
    expect(screen.getByText('Context Selectors')).toBeInTheDocument();
    expect(screen.getByTestId('body-content')).toBeInTheDocument();
  });

  it('localized boundary renders skeleton in body without unmounting header', async () => {
    render(
      <WorkspaceFrame.Root>
        <WorkspaceFrame.Header>
          <h1>Permanent Header</h1>
        </WorkspaceFrame.Header>
        <WorkspaceFrame.Body>
          <LocalizedBoundary isLoading={true} loadingGeometry={{ kind: 'table', columns: 8, rows: 6 }}>
            <div data-testid="actual-table">Table Data</div>
          </LocalizedBoundary>
        </WorkspaceFrame.Body>
      </WorkspaceFrame.Root>
    );

    // Header must remain visible and interactive
    expect(screen.getByText('Permanent Header')).toBeInTheDocument();
    // Actual table should not be shown while loading
    expect(screen.queryByTestId('actual-table')).not.toBeInTheDocument();
    // Localized skeleton must appear after latency threshold
    const skeleton = await screen.findByRole('status', { name: 'Đang tải nội dung' });
    expect(skeleton).toHaveAttribute('data-skeleton-kind', 'table');
    expect(skeleton.querySelectorAll('[data-skeleton-row]')).toHaveLength(6);
    expect(skeleton.querySelector('[data-skeleton-row]')?.querySelectorAll('[data-skeleton-cell]')).toHaveLength(8);
  });

  it('localized boundary renders error retry without affecting header', () => {
    const handleRetry = vi.fn();

    render(
      <WorkspaceFrame.Root>
        <WorkspaceFrame.Header>
          <h1>Permanent Header</h1>
        </WorkspaceFrame.Header>
        <WorkspaceFrame.Body>
          <LocalizedBoundary
            error={new Error('Network error on table fetch')}
            onRetry={handleRetry}
          >
            <div data-testid="actual-table">Table Data</div>
          </LocalizedBoundary>
        </WorkspaceFrame.Body>
      </WorkspaceFrame.Root>
    );

    expect(screen.getByText('Permanent Header')).toBeInTheDocument();
    expect(screen.getByText(/Network error on table fetch/i)).toBeInTheDocument();
    const retryBtn = screen.getByRole('button', { name: /thử lại/i });
    retryBtn.click();
    expect(handleRetry).toHaveBeenCalledOnce();
  });

  it('localized boundary renders content when healthy', () => {
    render(
      <LocalizedBoundary isLoading={false} error={null}>
        <div data-testid="healthy-table">Healthy Rows</div>
      </LocalizedBoundary>
    );

    expect(screen.getByTestId('healthy-table')).toBeInTheDocument();
  });

  it('removes the report region when permission is denied', () => {
    const view = (denied: boolean) => (
      <LocalizedBoundary hasExistingData={!denied} error={denied ? new ApiError(403, 'Không có quyền') : null}>
        <div role="region" aria-label="Báo cáo"><p>Existing report</p></div>
      </LocalizedBoundary>
    );
    const { rerender } = render(view(false));
    const report = screen.getByRole('region', { name: 'Báo cáo' });

    rerender(view(true));

    expect(screen.getByRole('alert')).toHaveTextContent('Không có quyền');
    expect(screen.queryByText('Existing report')).not.toBeInTheDocument();
    expect(report).not.toBeInTheDocument();
  });
});
