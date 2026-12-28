import { t } from '#lib/i18n.svelte.js';
import { apiFetch, apiMutate } from './http';
import type {
  ProjectDto,
  ProjectStatus,
  WorkspaceDto,
  WorkspaceMemberDto,
  WorkspaceQuotaDto,
  WorkspaceRole,
} from './types';

export function listWorkspaces(): Promise<WorkspaceDto[]> {
  return apiFetch<WorkspaceDto[]>('/workspaces');
}

export function createWorkspace(name: string): Promise<WorkspaceDto> {
  return apiMutate<WorkspaceDto>('/workspaces', 'POST', {
    jsonBody: { name },
    fallbackError: t("Failed to create team workspace","Không tạo được không gian nhóm"),
  });
}

export function updateWorkspace(workspaceId: string, name: string): Promise<WorkspaceDto> {
  return apiMutate<WorkspaceDto>(`/workspaces/${encodeURIComponent(workspaceId)}`, 'PATCH', {
    jsonBody: { name },
    fallbackError: t("Failed to update workspace","Không cập nhật được không gian"),
  });
}

export async function deleteWorkspace(workspaceId: string): Promise<void> {
  await apiMutate(`/workspaces/${encodeURIComponent(workspaceId)}`, 'DELETE', {
    fallbackError: t("Failed to delete workspace","Không xóa được không gian"),
  });
}

export function listWorkspaceMembers(workspaceId: string): Promise<WorkspaceMemberDto[]> {
  return apiFetch<WorkspaceMemberDto[]>(`/workspaces/${encodeURIComponent(workspaceId)}/members`);
}

export function inviteWorkspaceMember(
  workspaceId: string,
  payload: { email: string; role: WorkspaceRole }
): Promise<WorkspaceMemberDto> {
  return apiMutate<WorkspaceMemberDto>(`/workspaces/${encodeURIComponent(workspaceId)}/members`, 'POST', {
    jsonBody: payload,
    fallbackError: t("Failed to invite workspace member","Không mời được thành viên"),
  });
}

export function updateWorkspaceMemberRole(
  workspaceId: string,
  memberUserId: string,
  role: WorkspaceRole
): Promise<WorkspaceMemberDto> {
  return apiMutate<WorkspaceMemberDto>(
    `/workspaces/${encodeURIComponent(workspaceId)}/members/${encodeURIComponent(memberUserId)}`,
    'PATCH',
    {
      jsonBody: { role },
      fallbackError: t("Failed to update member role","Không đổi được quyền thành viên"),
    }
  );
}

export async function removeWorkspaceMember(workspaceId: string, memberUserId: string): Promise<void> {
  await apiMutate(
    `/workspaces/${encodeURIComponent(workspaceId)}/members/${encodeURIComponent(memberUserId)}`,
    'DELETE',
    {
      fallbackError: t("Failed to remove workspace member","Không xóa được thành viên"),
    }
  );
}

export function getWorkspaceQuota(workspaceId: string): Promise<WorkspaceQuotaDto> {
  return apiFetch<WorkspaceQuotaDto>(`/workspaces/${encodeURIComponent(workspaceId)}/quota`);
}

export function updateWorkspaceQuota(
  workspaceId: string,
  payload: { dailyRequestsLimit: number; dailyTokensLimit: number }
): Promise<WorkspaceQuotaDto> {
  return apiMutate<WorkspaceQuotaDto>(`/workspaces/${encodeURIComponent(workspaceId)}/quota`, 'PATCH', {
    jsonBody: payload,
    fallbackError: t("Failed to update workspace AI quota","Không cập nhật được hạn mức AI"),
  });
}

export function listProjects(filters?: {
  workspaceId?: string;
  status?: ProjectStatus;
}): Promise<ProjectDto[]> {
  const params = new URLSearchParams();
  if (filters?.workspaceId) params.set('workspaceId', filters.workspaceId);
  if (filters?.status) params.set('status', filters.status);
  const qs = params.toString();
  return apiFetch<ProjectDto[]>(`/projects${qs ? `?${qs}` : ''}`);
}

export function createProject(payload: {
  title: string;
  description?: string | null;
  color?: string | null;
  status?: ProjectStatus;
  workspaceId?: string;
}): Promise<ProjectDto> {
  return apiMutate<ProjectDto>('/projects', 'POST', {
    jsonBody: payload,
    fallbackError: t("Failed to create project","Không tạo được dự án"),
  });
}

export function updateProject(
  projectId: string,
  payload: {
    title?: string;
    description?: string | null;
    color?: string | null;
    status?: ProjectStatus;
  }
): Promise<ProjectDto> {
  return apiMutate<ProjectDto>(`/projects/${encodeURIComponent(projectId)}`, 'PATCH', {
    jsonBody: payload,
    fallbackError: t("Failed to update project","Không cập nhật được dự án"),
  });
}

export async function deleteProject(projectId: string): Promise<void> {
  await apiMutate(`/projects/${encodeURIComponent(projectId)}`, 'DELETE', {
    fallbackError: t("Failed to delete project","Không xóa được dự án"),
  });
}
