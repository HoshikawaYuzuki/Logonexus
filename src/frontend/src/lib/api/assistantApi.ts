import { t } from '#lib/i18n.svelte.js';
import { apiFetch, apiMutate } from './http';
import type {
  ApplyScheduleBlockInput,
  ApplyScheduleResponseDto,
  AssistantQuotaDto,
  HealthStatus,
  NoteSummarizeResponseDto,
  PlanScheduleResponseDto,
  QaRequest,
  QaResponseDto,
  SearchResponseDto,
  SearchScope,
  TaskBreakdownResponseDto,
} from './types';

export function getHealth(): Promise<HealthStatus> {
  return apiFetch<HealthStatus>('/health');
}

export function getAssistantQuota(): Promise<AssistantQuotaDto> {
  return apiFetch<AssistantQuotaDto>('/assistant/quota');
}

export function planSchedule(payload: {
  workspaceId?: string;
  dateFrom?: string;
  dateTo?: string;
  workHoursStart?: string;
  workHoursEnd?: string;
}): Promise<PlanScheduleResponseDto> {
  return apiMutate<PlanScheduleResponseDto>('/assistant/plan-schedule', 'POST', {
    jsonBody: payload,
    fallbackError: t("Failed to generate AI schedule plan","Không tạo được lịch AI"),
  });
}

export function applyPlannedSchedule(payload: {
  workspaceId?: string;
  createCalendarEvents?: boolean;
  blocks: ApplyScheduleBlockInput[];
}): Promise<ApplyScheduleResponseDto> {
  return apiMutate<ApplyScheduleResponseDto>('/assistant/plan-schedule/apply', 'POST', {
    jsonBody: payload,
    fallbackError: t("Failed to apply selected schedule blocks","Không áp dụng được khung giờ đã chọn"),
  });
}

export function generateTaskBreakdown(
  taskId: string,
  maxSubtasks = 6
): Promise<TaskBreakdownResponseDto> {
  return apiMutate<TaskBreakdownResponseDto>(
    `/tasks/${encodeURIComponent(taskId)}/ai-breakdown`,
    'POST',
    {
      jsonBody: { maxSubtasks },
      fallbackError: t("Failed to generate AI task breakdown","Không chia nhỏ được công việc bằng AI"),
    }
  );
}

export function summarizeNote(noteId: string): Promise<NoteSummarizeResponseDto> {
  return apiMutate<NoteSummarizeResponseDto>(
    `/notes/${encodeURIComponent(noteId)}/ai-summarize`,
    'POST',
    {
      jsonBody: {},
      fallbackError: t("Failed to summarize note with AI","Không tóm tắt được ghi chú bằng AI"),
    }
  );
}

export function searchWorkspace(params: {
  q: string;
  scope?: SearchScope;
  workspaceId?: string;
  semantic?: boolean;
  limit?: number;
}): Promise<SearchResponseDto> {
  const qs = new URLSearchParams();
  qs.set('q', params.q);
  if (params.scope) qs.set('scope', params.scope);
  if (params.workspaceId) qs.set('workspaceId', params.workspaceId);
  if (params.semantic !== undefined) qs.set('semantic', String(params.semantic));
  if (params.limit !== undefined) qs.set('limit', String(params.limit));
  return apiFetch<SearchResponseDto>(`/search?${qs.toString()}`);
}

export function askWorkspaceQa(payload: QaRequest): Promise<QaResponseDto> {
  return apiMutate<QaResponseDto>('/assistant/qa', 'POST', {
    jsonBody: payload,
    fallbackError: t("Failed to answer workspace question with AI","Không trả lời được câu hỏi bằng AI"),
  });
}
