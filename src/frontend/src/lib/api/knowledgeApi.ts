import { t } from '#lib/i18n.svelte.js';
import { ApiHttpError, apiFetch, apiMutate, fetchWithAntiforgery, readApiErrorInfo } from './http';
import type {
  ExtractKnowledgeResponse,
  KnowledgeEntityDto,
  KnowledgeFactDto,
  TaskItemDto,
  UpsertKnowledgeEntityRequest,
  UpsertKnowledgeFactRequest
} from './types';

export function getKnowledgeEntities(
  documentCollectionId: string,
  filters?: { category?: string; status?: string; search?: string }
): Promise<KnowledgeEntityDto[]> {
  const params = new URLSearchParams();
  if (filters?.category) params.set('category', filters.category);
  if (filters?.status) params.set('status', filters.status);
  if (filters?.search) params.set('search', filters.search);
  const qs = params.toString();
  return apiFetch<KnowledgeEntityDto[]>(
    `/documents/${encodeURIComponent(documentCollectionId)}/knowledge/entities${qs ? `?${qs}` : ''}`
  );
}

export function getKnowledgeFacts(
  documentCollectionId: string,
  filters?: { factType?: string; status?: string }
): Promise<KnowledgeFactDto[]> {
  const params = new URLSearchParams();
  if (filters?.factType) params.set('factType', filters.factType);
  if (filters?.status) params.set('status', filters.status);
  const qs = params.toString();
  return apiFetch<KnowledgeFactDto[]>(
    `/documents/${encodeURIComponent(documentCollectionId)}/knowledge/facts${qs ? `?${qs}` : ''}`
  );
}

export async function extractKnowledge(
  documentCollectionId: string,
  window?: { startOrder?: number; endOrder?: number; chunkIds?: string[] }
): Promise<ExtractKnowledgeResponse> {
  const res = await fetchWithAntiforgery(
    `/documents/${encodeURIComponent(documentCollectionId)}/knowledge/extract`,
    'POST',
    {
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(window ?? {})
    }
  );
  if (!res.ok) {
    const err = await readApiErrorInfo(res, `Knowledge extraction failed (${res.status})`);
    throw new ApiHttpError(err.message, res.status, err.code);
  }
  return (await res.json()) as ExtractKnowledgeResponse;
}

export function convertFactToTask(
  factId: string,
  overrides?: {
    title?: string;
    description?: string;
    priority?: string;
    projectId?: string;
    dueAt?: string;
    estimatedMinutes?: number;
  }
): Promise<TaskItemDto> {
  return apiMutate<TaskItemDto>(`/knowledge/facts/${encodeURIComponent(factId)}/convert-to-task`, 'POST', {
    jsonBody: overrides ?? {},
    fallbackError: t("Failed to convert action item to task","Không chuyển được mục hành động thành công việc"),
  });
}

export function createKnowledgeEntity(
  payload: UpsertKnowledgeEntityRequest & { canonicalName: string }
): Promise<KnowledgeEntityDto> {
  return apiMutate<KnowledgeEntityDto>('/knowledge/entities', 'POST', {
    jsonBody: payload,
    fallbackError: t("Failed to create entity","Không tạo được thực thể")
  });
}

export function updateKnowledgeEntity(
  entityId: string,
  payload: UpsertKnowledgeEntityRequest & { expectedVersion: number }
): Promise<KnowledgeEntityDto> {
  return apiMutate<KnowledgeEntityDto>(`/knowledge/entities/${encodeURIComponent(entityId)}`, 'PUT', {
    jsonBody: payload,
    fallbackError: t("Failed to update entity","Không cập nhật được thực thể")
  });
}

export async function deleteKnowledgeEntity(entityId: string): Promise<void> {
  await apiMutate<{ deleted: boolean }>(`/knowledge/entities/${encodeURIComponent(entityId)}`, 'DELETE', {
    fallbackError: t("Failed to delete entity","Không xóa được thực thể")
  });
}

export function createKnowledgeFact(
  payload: UpsertKnowledgeFactRequest & { factKey: string; summary: string }
): Promise<KnowledgeFactDto> {
  return apiMutate<KnowledgeFactDto>('/knowledge/facts', 'POST', {
    jsonBody: payload,
    fallbackError: t("Failed to create fact","Không tạo được dữ kiện")
  });
}

export function updateKnowledgeFact(
  factId: string,
  payload: UpsertKnowledgeFactRequest & { expectedVersion: number }
): Promise<KnowledgeFactDto> {
  return apiMutate<KnowledgeFactDto>(`/knowledge/facts/${encodeURIComponent(factId)}`, 'PUT', {
    jsonBody: payload,
    fallbackError: t("Failed to update fact","Không cập nhật được dữ kiện")
  });
}

export async function deleteKnowledgeFact(factId: string): Promise<void> {
  await apiMutate<{ deleted: boolean }>(`/knowledge/facts/${encodeURIComponent(factId)}`, 'DELETE', {
    fallbackError: t("Failed to delete fact","Không xóa được dữ kiện")
  });
}
