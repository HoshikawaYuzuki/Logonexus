import { localizedError } from '#lib/api/http.js';
import { getMe, logout } from '#lib/api/authApi.js';
import { getAssistantQuota } from '#lib/api/assistantApi.js';
import { listWorkspaces } from '#lib/api/workspaceApi.js';
import type { AssistantQuotaDto, AuthUser, WorkspaceDto, WorkspaceRole } from '#lib/api/types.js';

const ACTIVE_WORKSPACE_STORAGE_KEY = 'logonexus.activeWorkspaceId';

function readStoredWorkspaceId(): string | null {
  if (typeof window === 'undefined') return null;
  try {
    return window.localStorage.getItem(ACTIVE_WORKSPACE_STORAGE_KEY);
  } catch {
    return null;
  }
}

function writeStoredWorkspaceId(id: string | null): void {
  if (typeof window === 'undefined') return;
  try {
    if (id) {
      window.localStorage.setItem(ACTIVE_WORKSPACE_STORAGE_KEY, id);
    } else {
      window.localStorage.removeItem(ACTIVE_WORKSPACE_STORAGE_KEY);
    }
  } catch {
    // Ignore storage quota / privacy mode failures
  }
}

class WorkspaceSessionState {
  private generation = 0;
  user = $state<AuthUser | null>(null);
  quota = $state<AssistantQuotaDto | null>(null);
  workspaces = $state<WorkspaceDto[]>([]);
  activeWorkspaceId = $state<string | null>(null);
  loading = $state(true);
  error = $state<string | null>(null);

  activeWorkspace = $derived(
    this.workspaces.find((w) => w.id === this.activeWorkspaceId) ?? this.workspaces[0] ?? null
  );

  activeRole = $derived<WorkspaceRole>(this.activeWorkspace?.myRole ?? 'Owner');
  canWriteActiveWorkspace = $derived(this.activeRole !== 'Viewer');
  isActiveWorkspaceOwner = $derived(this.activeRole === 'Owner');

  private syncActiveWorkspaceSelection(list: WorkspaceDto[], preferredId?: string | null): void {
    if (list.length === 0) {
      this.activeWorkspaceId = null;
      writeStoredWorkspaceId(null);
      return;
    }

    const candidates = [preferredId, this.activeWorkspaceId, readStoredWorkspaceId()];
    const matched = candidates
      .filter((id): id is string => Boolean(id))
      .map((id) => list.find((w) => w.id === id))
      .find((ws): ws is WorkspaceDto => Boolean(ws));

    const chosen = matched ?? list.find((w) => w.isPersonal) ?? list[0];
    this.activeWorkspaceId = chosen.id;
    writeStoredWorkspaceId(chosen.id);
  }

  setActiveWorkspace(workspaceId: string): void {
    if (this.workspaces.some((w) => w.id === workspaceId)) {
      this.activeWorkspaceId = workspaceId;
      writeStoredWorkspaceId(workspaceId);
    }
  }

  async load(): Promise<void> {
    const generation = ++this.generation;
    this.loading = true;
    this.error = null;
    try {
      const me = await getMe();
      if (generation !== this.generation) return;
      if (me?.id !== this.user?.id) {
        this.quota = null;
        this.workspaces = [];
        this.activeWorkspaceId = null;
      }
      this.user = me;
      if (me) {
        const [q, wsList] = await Promise.all([
          getAssistantQuota().catch(() => null),
          listWorkspaces().catch(() => [] as WorkspaceDto[]),
        ]);
        if (generation !== this.generation) return;
        this.quota = q;
        this.workspaces = wsList;
        this.syncActiveWorkspaceSelection(wsList);
      } else {
        this.quota = null;
        this.workspaces = [];
        this.activeWorkspaceId = null;
      }
    } catch (e) {
      if (generation !== this.generation) return;
      this.expire();
      this.error = e instanceof Error ? e.message : localizedError("Unable to check workspace session.");
    } finally {
      if (generation === this.generation) this.loading = false;
    }
  }

  async refreshWorkspaces(preferredWorkspaceId?: string | null): Promise<WorkspaceDto[]> {
    const generation = this.generation;
    const userId = this.user?.id;
    if (!this.user) {
      this.workspaces = [];
      this.activeWorkspaceId = null;
      return [];
    }
    try {
      const wsList = await listWorkspaces();
      if (generation !== this.generation || userId !== this.user?.id) return this.workspaces;
      this.workspaces = wsList;
      this.syncActiveWorkspaceSelection(wsList, preferredWorkspaceId);
      return wsList;
    } catch (e) {
      if (generation !== this.generation || userId !== this.user?.id) return this.workspaces;
      this.error = e instanceof Error ? e.message : localizedError("Unable to refresh workspaces.");
      return this.workspaces;
    }
  }

  async refreshQuota(): Promise<void> {
    const generation = this.generation;
    const userId = this.user?.id;
    if (!this.user) {
      this.quota = null;
      return;
    }
    try {
      const quota = await getAssistantQuota();
      if (generation !== this.generation || userId !== this.user?.id) return;
      this.quota = quota;
    } catch (e) {
      if (generation !== this.generation || userId !== this.user?.id) return;
      this.error = e instanceof Error ? e.message : localizedError("Unable to refresh AI quota.");
    }
  }

  expire(): void {
    ++this.generation;
    this.loading = false;
    this.error = null;
    this.user = null;
    this.quota = null;
    this.workspaces = [];
    this.activeWorkspaceId = null;
    writeStoredWorkspaceId(null);
  }

  async signOut(): Promise<void> {
    await logout();
    this.expire();
  }
}

export const workspaceSession = new WorkspaceSessionState();
