import { apiFetch } from './http';
export interface MemberCandidate { userId: string; displayName: string; email: string; }
export function searchMemberCandidates(workspaceId: string, query: string): Promise<MemberCandidate[]> {
  return apiFetch<MemberCandidate[]>(`/workspaces/${encodeURIComponent(workspaceId)}/member-candidates?q=${encodeURIComponent(query)}`);
}
