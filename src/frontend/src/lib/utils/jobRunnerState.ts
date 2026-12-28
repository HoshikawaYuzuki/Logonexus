import type { ProcessingJobDetail } from '../api/types';

export interface QuotaCheckResult {
  valid: boolean;
  value?: number;
  error?: string;
}

export interface BudgetPrefillSuggestion {
  key: string;
  tokensInput: string;
  requestsInput: string;
}

export function computeBudgetPrefill(job: ProcessingJobDetail): BudgetPrefillSuggestion {
  const curMaxTokens = job.maxTotalTokens ?? 100_000;
  const curMaxRequests = job.maxRequests ?? 200;
  const curUsedTokens = job.totalTokens ?? 0;
  const curUsedRequests = job.requestCount ?? 0;
  const key = `${job.id}:${job.status}:${curMaxTokens}:${curMaxRequests}:${curUsedTokens}:${curUsedRequests}`;

  const tokensExhausted = curUsedTokens >= curMaxTokens;
  const requestsExhausted = curUsedRequests >= curMaxRequests;

  return {
    key,
    tokensInput: String(tokensExhausted ? curMaxTokens + 100_000 : curMaxTokens),
    requestsInput: String(requestsExhausted ? curMaxRequests + 200 : curMaxRequests)
  };
}

export function validateBudgetIncreaseChecks(
  tokCheck: QuotaCheckResult,
  reqCheck: QuotaCheckResult,
  job: ProcessingJobDetail
): { valid: boolean; maxTotalTokens: number; maxRequests: number; error: string | null } {
  if (!tokCheck.valid || tokCheck.value === undefined) {
    return { valid: false, maxTotalTokens: 0, maxRequests: 0, error: tokCheck.error ?? 'Invalid token budget.' };
  }
  if (!reqCheck.valid || reqCheck.value === undefined) {
    return { valid: false, maxTotalTokens: 0, maxRequests: 0, error: reqCheck.error ?? 'Invalid request budget.' };
  }

  const curMaxTokens = job.maxTotalTokens ?? 100_000;
  const curMaxRequests = job.maxRequests ?? 200;
  const curUsedTokens = job.totalTokens ?? 0;
  const curUsedRequests = job.requestCount ?? 0;

  if (tokCheck.value < Math.max(curMaxTokens, curUsedTokens)) {
    return {
      valid: false,
      maxTotalTokens: tokCheck.value,
      maxRequests: reqCheck.value,
      error: `New maxTotalTokens must be >= current limit and used tokens (${Math.max(curMaxTokens, curUsedTokens).toLocaleString()}).`
    };
  }

  if (reqCheck.value < Math.max(curMaxRequests, curUsedRequests)) {
    return {
      valid: false,
      maxTotalTokens: tokCheck.value,
      maxRequests: reqCheck.value,
      error: `New maxRequests must be >= current limit and used requests (${Math.max(curMaxRequests, curUsedRequests).toLocaleString()}).`
    };
  }

  return { valid: true, maxTotalTokens: tokCheck.value, maxRequests: reqCheck.value, error: null };
}

export function isActiveJobResponseCurrent(
  currentJobId: string | null,
  targetId: string,
  currentGeneration: number,
  expectedGeneration: number
): boolean {
  return currentJobId === targetId && currentGeneration === expectedGeneration;
}

export function shouldContinueJobPolling(
  activeJobId: string | null,
  detail: ProcessingJobDetail | null
): boolean {
  if (!activeJobId) return false;
  if (!detail) return true;
  return detail.status === 'Created' || detail.status === 'Queued' || detail.status === 'Processing';
}
