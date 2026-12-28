import { t } from '#lib/i18n.svelte.js';
import { apiFetch, apiMutate } from './http';
import type { NoteDto } from './types';

export function listNotes(filters?: {
  workspaceId?: string;
  projectId?: string;
  tag?: string;
  pinned?: boolean;
  q?: string;
}): Promise<NoteDto[]> {
  const params = new URLSearchParams();
  if (filters?.workspaceId) params.set('workspaceId', filters.workspaceId);
  if (filters?.projectId) params.set('projectId', filters.projectId);
  if (filters?.tag) params.set('tag', filters.tag);
  if (filters?.pinned !== undefined) params.set('pinned', String(filters.pinned));
  if (filters?.q) params.set('q', filters.q);
  const qs = params.toString();
  return apiFetch<NoteDto[]>(`/notes${qs ? `?${qs}` : ''}`);
}

export function getNote(noteId: string): Promise<NoteDto> {
  return apiFetch<NoteDto>(`/notes/${encodeURIComponent(noteId)}`);
}

export function createNote(payload: {
  title: string;
  content?: string;
  tags?: string[];
  projectId?: string | null;
  workspaceId?: string;
  isPinned?: boolean;
}): Promise<NoteDto> {
  return apiMutate<NoteDto>('/notes', 'POST', {
    jsonBody: payload,
    fallbackError: t("Failed to create note","Không tạo được ghi chú"),
  });
}

export function updateNote(
  noteId: string,
  payload: {
    expectedUpdatedAt: string;
    title?: string;
    content?: string;
    tags?: string[];
    projectId?: string | null;
    isPinned?: boolean;
  }
): Promise<NoteDto> {
  return apiMutate<NoteDto>(`/notes/${encodeURIComponent(noteId)}`, 'PATCH', {
    jsonBody: payload,
    fallbackError: t("Failed to update note","Không cập nhật được ghi chú"),
  });
}

export async function deleteNote(noteId: string): Promise<void> {
  await apiMutate(`/notes/${encodeURIComponent(noteId)}`, 'DELETE', {
    fallbackError: t("Failed to delete note","Không xóa được ghi chú"),
  });
}

export interface NoteRevision {
  id: string; title: string; content: string; editedByUserId: string;
  savedAt: string; noteUpdatedAt: string; tags: string[]; isPinned: boolean; projectId?: string | null;
}
export function getNoteHistory(id: string): Promise<NoteRevision[]> {
  return apiFetch('/notes/' + encodeURIComponent(id) + '/history');
}
export function restoreNoteRevision(id: string, revisionId: string, expectedUpdatedAt: string): Promise<NoteDto> {
  return apiMutate('/notes/' + encodeURIComponent(id) + '/history/' + encodeURIComponent(revisionId) + '/restore', 'POST', { jsonBody: { expectedUpdatedAt } });
}


export type NoteSummaryDto = Omit<NoteDto, 'content'>;
export interface NoteBrowserResponse { notes: NoteSummaryDto[]; selected: NoteDto | null; }
export function loadNoteBrowser(workspaceId: string, selectedId?: string, q?: string, detail = true): Promise<NoteBrowserResponse> {
  const params = new URLSearchParams({ workspaceId });
  if (selectedId) params.set('selectedId', selectedId);
  if (q) params.set('q', q);
  if (!detail) params.set('detail', 'false');
  return apiFetch<NoteBrowserResponse>(`/notes/browser?${params}`);
}
export async function listNoteSummaries(workspaceId: string, limit?: number): Promise<NoteSummaryDto[]> {
  return (await apiFetch<NoteBrowserResponse>(`/notes/browser?workspaceId=${encodeURIComponent(workspaceId)}&detail=false${limit ? '&limit=' + limit : ''}`)).notes;
}
