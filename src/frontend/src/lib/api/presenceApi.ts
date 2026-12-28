import { apiMutate } from './http.js';
import type { WorkspaceRole } from './types.js';
import { t } from '#lib/i18n.svelte.js';

export type OnlineMember = {
  userId: string;
  email: string;
  displayName: string;
  role: WorkspaceRole;
  lastSeenAt: string;
};

export function heartbeat(workspaceId: string): Promise<OnlineMember[]> {
  return apiMutate<OnlineMember[]>(`/workspaces/${encodeURIComponent(workspaceId)}/presence`, 'POST', {
    fallbackError: t('Could not refresh online members.', 'Không thể cập nhật thành viên trực tuyến.'),
  });
}
