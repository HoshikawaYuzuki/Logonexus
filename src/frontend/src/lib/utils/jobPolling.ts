import type {
  ProcessingJobDetail,
  ProcessingJobStatusDto,
  ProcessingJobSummary
} from '../api/types';

export function mergeStatusIntoJobSummary<T extends ProcessingJobSummary>(
  summary: T,
  status: ProcessingJobStatusDto
): T {
  return {
    ...summary,
    status: status.status,
    totalItems: status.totalItems,
    completedItems: status.completedItems,
    promptTokens: status.promptTokens,
    completionTokens: status.completionTokens,
    totalTokens: status.totalTokens,
    requestCount: status.requestCount,
    maxTotalTokens: status.maxTotalTokens,
    maxRequests: status.maxRequests,
    remainingTotalTokens: status.remainingTotalTokens,
    remainingRequests: status.remainingRequests,
    budgetRevision: status.budgetRevision,
    transientRetryCount: status.transientRetryCount,
    repairCount: status.repairCount,
    actualModel: status.actualModel ?? summary.actualModel,
    processingDurationMs: status.processingDurationMs ?? summary.processingDurationMs,
    errorCode: status.errorCode,
    errorMessage: status.errorMessage,
    updatedAt: status.updatedAt
  };
}

export function applyStatusToJobDetail(
  detail: ProcessingJobDetail,
  _summaryFallback: ProcessingJobSummary | undefined,
  status: ProcessingJobStatusDto
): ProcessingJobDetail {
  return mergeStatusIntoJobSummary(detail, status);
}

export function shouldFetchFullJobDetail(
  current: ProcessingJobDetail | null,
  nextStatus: ProcessingJobStatusDto
): boolean {
  if (!current) return true;
  if (current.status !== nextStatus.status) return true;
  if (current.completedItems !== nextStatus.completedItems) return true;
  if ((current.budgetRevision ?? 0) !== nextStatus.budgetRevision) return true;
  return false;
}

export function isTerminalJobStatus(status: ProcessingJobSummary['status'] | undefined): boolean {
  return status === 'Completed' || status === 'Failed' || status === 'Cancelled';
}

export function isValidPositiveQuotaInput(
  raw: string | number | null | undefined
): { valid: boolean; value?: number; error?: string } {
  const s = raw === null || raw === undefined ? '' : String(raw).trim();
  if (!s) return { valid: false, error: 'Value is required.' };
  if (!/^\d+$/.test(s)) return { valid: false, error: 'Must be a positive whole integer.' };
  const n = Number(s);
  if (!Number.isSafeInteger(n) || n <= 0 || n > 2_147_483_647) {
    return { valid: false, error: 'Value must be between 1 and 2,147,483,647.' };
  }
  return { valid: true, value: n };
}
