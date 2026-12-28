import { t } from '#lib/i18n.svelte.js';
import { API_BASE, ApiHttpError, apiFetch, fetchWithAntiforgery, readApiErrorInfo } from './http';
import type {
  ProcessingJobDetail,
  ProcessingJobStatusDto,
  ProcessingJobSummary,
  ProcessingJobType
} from './types';

export function getDocumentJobs(documentCollectionId: string): Promise<ProcessingJobSummary[]> {
  return apiFetch<ProcessingJobSummary[]>(`/documents/${encodeURIComponent(documentCollectionId)}/jobs`);
}

export function getJobs(workspaceId?: string): Promise<ProcessingJobSummary[]> {
  const qs = workspaceId ? `?workspaceId=${encodeURIComponent(workspaceId)}` : '';
  return apiFetch<ProcessingJobSummary[]>(`/jobs${qs}`);
}

export function getJob(jobId: string): Promise<ProcessingJobDetail> {
  return apiFetch<ProcessingJobDetail>(`/jobs/${encodeURIComponent(jobId)}`);
}

export interface JobStatusPollResult {
  notModified: boolean;
  etag: string | null;
  status: ProcessingJobStatusDto | null;
}

export async function getJobStatus(
  jobId: string,
  ifNoneMatch?: string | null
): Promise<JobStatusPollResult> {
  const headers: Record<string, string> = {};
  if (ifNoneMatch) {
    headers['If-None-Match'] = ifNoneMatch;
  }

  const res = await fetch(`${API_BASE}/jobs/${encodeURIComponent(jobId)}/status`, {
    credentials: 'include',
    headers
  });

  const etag = res.headers.get('ETag');
  if (res.status === 304) {
    return { notModified: true, etag: etag ?? ifNoneMatch ?? null, status: null };
  }

  if (!res.ok) {
    const err = await readApiErrorInfo(res, `Failed to get job status (${res.status})`);
    throw new ApiHttpError(err.message, res.status, err.code);
  }

  return {
    notModified: false,
    etag,
    status: (await res.json()) as ProcessingJobStatusDto
  };
}

export async function createJob(params: {
  documentCollectionId?: string | null;
  workspaceId?: string | null;
  jobType?: ProcessingJobType;
  maxTotalTokens?: number;
  maxRequests?: number;
}): Promise<ProcessingJobSummary> {
  const res = await fetchWithAntiforgery('/jobs', 'POST', {
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      documentCollectionId: params.documentCollectionId ?? null,
      workspaceId: params.workspaceId ?? undefined,
      jobType: params.jobType ?? 'KnowledgeExtract',
      maxTotalTokens: params.maxTotalTokens,
      maxRequests: params.maxRequests
    })
  });

  if (!res.ok) {
    const err = await readApiErrorInfo(res, `Failed to start processing job (${res.status})`);
    throw new ApiHttpError(err.message, res.status, err.code);
  }

  return (await res.json()) as ProcessingJobSummary;
}

export async function cancelJob(jobId: string): Promise<void> {
  const res = await fetchWithAntiforgery(`/jobs/${encodeURIComponent(jobId)}/cancel`, 'POST');

  if (!res.ok) {
    const err = await readApiErrorInfo(res, `Failed to cancel job (${res.status})`);
    throw new ApiHttpError(err.message, res.status, err.code);
  }
}

export async function updateJobBudget(
  jobId: string,
  payload: {
    maxTotalTokens: number;
    maxRequests: number;
    expectedBudgetRevision: number;
  }
): Promise<ProcessingJobSummary> {
  const res = await fetchWithAntiforgery(`/jobs/${encodeURIComponent(jobId)}/budget`, 'PATCH', {
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(payload)
  });

  if (!res.ok) {
    const err = await readApiErrorInfo(res, `Failed to update job budget (${res.status})`);
    throw new ApiHttpError(err.message, res.status, err.code);
  }

  return (await res.json()) as ProcessingJobSummary;
}

export async function retryJob(jobId: string): Promise<ProcessingJobSummary> {
  const res = await fetchWithAntiforgery(`/jobs/${encodeURIComponent(jobId)}/retry`, 'POST');

  if (!res.ok) {
    const err = await readApiErrorInfo(res, `Failed to retry job (${res.status})`);
    throw new ApiHttpError(err.message, res.status, err.code);
  }

  return (await res.json()) as ProcessingJobSummary;
}
