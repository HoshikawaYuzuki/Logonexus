import { t } from '#lib/i18n.svelte.js';
import { apiFetch, apiMutate } from './http';
import type { AgendaResponseDto, CalendarEventDto } from './types';

export function listCalendarEvents(filters?: {
  workspaceId?: string;
  projectId?: string;
  from?: string;
  to?: string;
}): Promise<CalendarEventDto[]> {
  const params = new URLSearchParams();
  if (filters?.workspaceId) params.set('workspaceId', filters.workspaceId);
  if (filters?.projectId) params.set('projectId', filters.projectId);
  if (filters?.from) params.set('from', filters.from);
  if (filters?.to) params.set('to', filters.to);
  const qs = params.toString();
  return apiFetch<CalendarEventDto[]>(`/calendar/events${qs ? `?${qs}` : ''}`);
}

export function createCalendarEvent(payload: {
  parentEventId?: string | null;
  repeatWeeks?: number;
  title: string;
  startAt: string;
  endAt: string;
  description?: string | null;
  allDay?: boolean;
  projectId?: string | null;
  taskItemId?: string | null;
  workspaceId?: string;
}): Promise<CalendarEventDto> {
  return apiMutate<CalendarEventDto>('/calendar/events', 'POST', {
    jsonBody: payload,
    fallbackError: t("Failed to create calendar event","Không tạo được sự kiện"),
  });
}

export function updateCalendarEvent(
  eventId: string,
  payload: {
    parentEventId?: string | null;
    title?: string;
    startAt?: string;
    endAt?: string;
    description?: string | null;
    allDay?: boolean;
    projectId?: string | null;
    taskItemId?: string | null;
  }
): Promise<CalendarEventDto> {
  return apiMutate<CalendarEventDto>(`/calendar/events/${encodeURIComponent(eventId)}`, 'PATCH', {
    jsonBody: payload,
    fallbackError: t("Failed to update calendar event","Không cập nhật được sự kiện"),
  });
}

export async function deleteCalendarEvent(eventId: string): Promise<void> {
  await apiMutate(`/calendar/events/${encodeURIComponent(eventId)}`, 'DELETE', {
    fallbackError: t("Failed to delete calendar event","Không xóa được sự kiện"),
  });
}

export function getAgenda(filters?: {
  workspaceId?: string;
  from?: string;
  to?: string;
}): Promise<AgendaResponseDto> {
  const params = new URLSearchParams();
  params.set("compact", "true");
  if (filters?.workspaceId) params.set('workspaceId', filters.workspaceId);
  if (filters?.from) params.set('from', filters.from);
  if (filters?.to) params.set('to', filters.to);
  const qs = params.toString();
  return apiFetch<AgendaResponseDto>(`/calendar/agenda${qs ? `?${qs}` : ''}`);
}
