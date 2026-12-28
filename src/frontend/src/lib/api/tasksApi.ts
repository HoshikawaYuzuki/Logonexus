import { t } from '#lib/i18n.svelte.js';
import { apiFetch, apiMutate } from './http';
import type { TaskChecklistItemDto, TaskItemDto, TaskItemStatus, TaskPriority } from './types';

export interface TaskFilterParams {
  workspaceId?: string;
  projectId?: string;
  assigneeUserId?: string;
  status?: TaskItemStatus;
  priority?: TaskPriority;
  tag?: string;
  dueFrom?: string;
  dueTo?: string;
  q?: string;
}

export function listTasks(filters?: TaskFilterParams): Promise<TaskItemDto[]> {
  const params = new URLSearchParams();
  if (filters?.workspaceId) params.set('workspaceId', filters.workspaceId);
  if (filters?.projectId) params.set('projectId', filters.projectId);
  if (filters?.assigneeUserId) params.set('assigneeUserId', filters.assigneeUserId);
  if (filters?.status) params.set('status', filters.status);
  if (filters?.priority) params.set('priority', filters.priority);
  if (filters?.tag) params.set('tag', filters.tag);
  if (filters?.dueFrom) params.set('dueFrom', filters.dueFrom);
  if (filters?.dueTo) params.set('dueTo', filters.dueTo);
  if (filters?.q) params.set('q', filters.q);
  const qs = params.toString();
  return apiFetch<TaskItemDto[]>(`/tasks${qs ? `?${qs}` : ''}`);
}

export function getTask(taskId: string): Promise<TaskItemDto> {
  return apiFetch<TaskItemDto>(`/tasks/${encodeURIComponent(taskId)}`);
}

export function createTask(payload: {
  title: string;
  description?: string | null;
  status?: TaskItemStatus;
  priority?: TaskPriority;
  projectId?: string | null;
  workspaceId?: string;
  assigneeUserId?: string | null;
  dueAt?: string | null;
  scheduledStartAt?: string | null;
  scheduledEndAt?: string | null;
  estimatedMinutes?: number | null;
  tags?: string[];
  sourceNoteId?: string | null;
  sourceDocumentCollectionId?: string | null;
  orderIndex?: number;
  checklistItems?: { title: string; isDone?: boolean; orderIndex?: number }[];
}): Promise<TaskItemDto> {
  return apiMutate<TaskItemDto>('/tasks', 'POST', {
    jsonBody: payload,
    fallbackError: t("Failed to create task","Không tạo được công việc"),
  });
}

export function updateTask(
  taskId: string,
  payload: {
    title?: string;
    description?: string | null;
    status?: TaskItemStatus;
    priority?: TaskPriority;
    projectId?: string | null;
    assigneeUserId?: string | null;
    dueAt?: string | null;
    scheduledStartAt?: string | null;
    scheduledEndAt?: string | null;
    estimatedMinutes?: number | null;
    tags?: string[];
    orderIndex?: number;
  }
): Promise<TaskItemDto> {
  return apiMutate<TaskItemDto>(`/tasks/${encodeURIComponent(taskId)}`, 'PATCH', {
    jsonBody: payload,
    fallbackError: t("Failed to update task","Không cập nhật được công việc"),
  });
}

export async function deleteTask(taskId: string): Promise<void> {
  await apiMutate(`/tasks/${encodeURIComponent(taskId)}`, 'DELETE', {
    fallbackError: t("Failed to delete task","Không xóa được công việc"),
  });
}

export function replaceTaskChecklists(
  taskId: string,
  items: { id?: string | null; title: string; isDone: boolean; orderIndex?: number }[]
): Promise<TaskItemDto> {
  return apiMutate<TaskItemDto>(`/tasks/${encodeURIComponent(taskId)}/checklists`, 'PUT', {
    jsonBody: { items },
    fallbackError: t("Failed to update checklist items","Không thể thực hiện thao tác. Vui lòng thử lại."),
  });
}

export function addChecklistItem(
  taskId: string,
  payload: { title: string; isDone?: boolean; orderIndex?: number }
): Promise<TaskChecklistItemDto> {
  return apiMutate<TaskChecklistItemDto>(`/tasks/${encodeURIComponent(taskId)}/checklists`, 'POST', {
    jsonBody: payload,
    fallbackError: t("Failed to add checklist item","Không thể thực hiện thao tác. Vui lòng thử lại."),
  });
}

export function updateChecklistItem(
  taskId: string,
  itemId: string,
  payload: { title?: string; isDone?: boolean; orderIndex?: number }
): Promise<TaskChecklistItemDto> {
  return apiMutate<TaskChecklistItemDto>(
    `/tasks/${encodeURIComponent(taskId)}/checklists/${encodeURIComponent(itemId)}`,
    'PATCH',
    {
      jsonBody: payload,
      fallbackError: t("Failed to update checklist item","Không thể thực hiện thao tác. Vui lòng thử lại."),
    }
  );
}

export async function deleteChecklistItem(taskId: string, itemId: string): Promise<void> {
  await apiMutate(
    `/tasks/${encodeURIComponent(taskId)}/checklists/${encodeURIComponent(itemId)}`,
    'DELETE',
    { fallbackError: t("Failed to delete checklist item","Không thể thực hiện thao tác. Vui lòng thử lại.") }
  );
}

export type TaskSummaryDto = Pick<TaskItemDto, 'id' | 'workspaceId' | 'projectId' | 'projectTitle' | 'projectColor' | 'title' | 'status' | 'priority' | 'dueAt' | 'scheduledStartAt' | 'scheduledEndAt' | 'estimatedMinutes' | 'orderIndex' | 'createdAt' | 'updatedAt'>;
export function listTaskSummaries(workspaceId: string): Promise<TaskSummaryDto[]> {
  return apiFetch<TaskSummaryDto[]>(`/tasks/summaries?workspaceId=${encodeURIComponent(workspaceId)}`);
}
