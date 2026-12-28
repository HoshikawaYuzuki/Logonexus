<script lang="ts">
  import { t, dateLocale, enumLabel } from '#lib/i18n.svelte.js';
  import type { ProjectDto, ProjectStatus, WorkspaceDto } from '#lib/api/types.js';

  interface Props {
    workspace: WorkspaceDto | null;
    projects: ProjectDto[];
    selectedProjectId: string | null;
    showArchived?: boolean;
    busy?: boolean;
    onSelectProject: (projectId: string | null) => void;
    onToggleShowArchived: () => void;
    onRenameWorkspace: (name: string) => Promise<void>;
    onCreateProject: (payload: {
      title: string;
      color?: string | null;
      description?: string | null;
    }) => Promise<void>;
    onUpdateProject: (
      projectId: string,
      payload: {
        title?: string;
        color?: string | null;
        description?: string | null;
        status?: ProjectStatus;
      }
    ) => Promise<void>;
    onDeleteProject: (projectId: string) => Promise<void>;
  }

  let {
    workspace,
    projects,
    selectedProjectId,
    showArchived = false,
    busy = false,
    onSelectProject,
    onToggleShowArchived,
    onRenameWorkspace,
    onCreateProject,
    onUpdateProject,
    onDeleteProject,
  }: Props = $props();

  const colorPresets = ['#2563EB', '#059669', '#D97706', '#DC2626', '#7C3AED', '#0891B2'];

  let editingWorkspace = $state(false);
  let workspaceNameDraft = $state('');

  let showCreateForm = $state(false);
  let newTitle = $state('');
  let newColor = $state('#2563EB');
  let newDescription = $state('');

  let editingProjectId = $state<string | null>(null);
  let editTitle = $state('');
  let editColor = $state('#2563EB');
  let editDescription = $state('');

  function toggleWorkspaceRename() {
    if (!editingWorkspace) {
      workspaceNameDraft = workspace?.name ?? '';
      editingWorkspace = true;
    } else {
      editingWorkspace = false;
    }
  }

  let visibleProjects = $derived(
    showArchived ? projects : projects.filter((p) => p.status === 'Active')
  );

  async function submitWorkspaceRename(e: SubmitEvent) {
    e.preventDefault();
    if (!workspaceNameDraft.trim()) return;
    await onRenameWorkspace(workspaceNameDraft.trim());
    editingWorkspace = false;
  }

  async function submitCreateProject(e: SubmitEvent) {
    e.preventDefault();
    if (!newTitle.trim()) return;
    await onCreateProject({
      title: newTitle.trim(),
      color: newColor,
      description: newDescription.trim() || null,
    });
    newTitle = '';
    newDescription = '';
    showCreateForm = false;
  }

  function startEditProject(proj: ProjectDto) {
    editingProjectId = proj.id;
    editTitle = proj.title;
    editColor = proj.color || '#2563EB';
    editDescription = proj.description ?? '';
  }

  async function submitEditProject(e: SubmitEvent, projectId: string) {
    e.preventDefault();
    if (!editTitle.trim()) return;
    await onUpdateProject(projectId, {
      title: editTitle.trim(),
      color: editColor,
      description: editDescription.trim() || null,
    });
    editingProjectId = null;
  }
</script>

<aside class="rounded-xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 space-y-5">
  <!-- Workspace Header -->
  <div class="border-b border-slate-100 dark:border-slate-800 pb-3 space-y-2">
    <div class="flex items-center justify-between gap-2">
      <span class="text-[11px] font-semibold uppercase tracking-wide text-slate-400">{t("Workspace","Không gian làm việc")}</span>
      {#if workspace}
        <button
          type="button"
          onclick={toggleWorkspaceRename}
          class="text-[11px] text-blue-600 hover:underline"
        >
          {editingWorkspace ? t("Cancel","Hủy") : t("Rename","Đổi tên")}
        </button>
      {/if}
    </div>

    {#if editingWorkspace && workspace}
      <form onsubmit={submitWorkspaceRename} class="flex gap-1.5">
        <input
          type="text"
          bind:value={workspaceNameDraft}
          maxlength={200}
          aria-label={t("Workspace name","Tên không gian")}
          class="flex-1 min-w-0 px-2 py-1 text-xs rounded border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950"
        />
        <button
          type="submit"
          disabled={busy || !workspaceNameDraft.trim()}
          class="px-2.5 py-1 text-xs font-medium rounded bg-blue-600 text-white disabled:opacity-50"
        >{t("Save","Lưu")}</button>
      </form>
    {:else}
      <div class="font-semibold text-sm text-slate-900 dark:text-slate-100 truncate">
        {workspace?.name ?? t("Personal Workspace","Không gian cá nhân")}
      </div>
    {/if}
  </div>

  <!-- Projects List -->
  <div class="space-y-2">
    <div class="flex items-center justify-between gap-2">
      <h2 class="text-xs font-semibold uppercase tracking-wide text-slate-500">
        {t('Projects', 'Dự án')} ({visibleProjects.length})
      </h2>
      <button
        type="button"
        onclick={() => (showCreateForm = !showCreateForm)}
        class="px-2 py-0.5 text-xs font-medium rounded bg-blue-50 dark:bg-blue-950/50 text-blue-700 dark:text-blue-300 hover:bg-blue-100"
      >
        {showCreateForm ? t("Close","Đóng") : t('+ Project', '+ Dự án')}
      </button>
    </div>

    {#if showCreateForm}
      <form onsubmit={submitCreateProject} class="p-3 rounded-lg border border-slate-200 dark:border-slate-800 bg-slate-50 dark:bg-slate-950 space-y-2.5">
        <input
          type="text"
          bind:value={newTitle}
          placeholder={t("Project title...","Tên dự án...")}
          maxlength={256}
          aria-label={t("New project title","Tên dự án mới")}
          class="w-full px-2.5 py-1.5 text-xs rounded border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-900"
          required
        />
        <textarea
          bind:value={newDescription}
          rows={2}
          placeholder={t("Optional description...","Mô tả (không bắt buộc)...")}
          maxlength={2000}
          aria-label={t("New project description","Mô tả dự án mới")}
          class="w-full px-2.5 py-1.5 text-xs rounded border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-900"
        ></textarea>
        <div class="flex items-center gap-1.5">
          <span class="text-[11px] text-slate-500 mr-1">{t("Color:","Màu sắc:")}</span>
          {#each colorPresets as swatch (swatch)}
            <button
              type="button"
              onclick={() => (newColor = swatch)}
              aria-label={t('Select color ', 'Chọn màu ') + swatch}
              class="w-5 h-5 rounded-full border-2 transition-transform {newColor === swatch
                ? 'border-slate-900 dark:border-white scale-110'
                : 'border-transparent'}"
              style="background-color: {swatch}"
            ></button>
          {/each}
        </div>
        <button
          type="submit"
          disabled={busy || !newTitle.trim()}
          class="w-full py-1.5 rounded bg-blue-600 hover:bg-blue-700 text-white text-xs font-semibold disabled:opacity-50"
        >{t("Create project","Tạo dự án")}</button>
      </form>
    {/if}

    <div class="space-y-1 text-xs">
      <button
        type="button"
        onclick={() => onSelectProject(null)}
        class="w-full flex items-center justify-between px-2.5 py-2 rounded-lg text-left transition-colors {selectedProjectId === null
          ? 'bg-blue-50 text-blue-700 dark:bg-blue-950/50 dark:text-blue-300 font-semibold'
          : 'text-slate-700 dark:text-slate-300 hover:bg-slate-100 dark:hover:bg-slate-800'}"
      >
        <span>{t("All tasks","Mọi công việc")}</span>
      </button>

      {#each visibleProjects as project (project.id)}
        <div class="rounded-lg border transition-colors {selectedProjectId === project.id
          ? 'border-blue-400 bg-blue-50/40 dark:bg-blue-950/20'
          : 'border-transparent hover:bg-slate-50 dark:hover:bg-slate-800/50'}">
          {#if editingProjectId === project.id}
            <form onsubmit={(e) => submitEditProject(e, project.id)} class="p-2.5 space-y-2">
              <input
                type="text"
                bind:value={editTitle}
                maxlength={256}
                aria-label={t("Edit project title","Sửa tên dự án")}
                class="w-full px-2 py-1 text-xs rounded border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-900"
                required
              />
              <input
                type="text"
                bind:value={editDescription}
                placeholder={t("Description...","Mô tả...")}
                maxlength={2000}
                aria-label={t("Edit project description","Sửa mô tả dự án")}
                class="w-full px-2 py-1 text-xs rounded border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-900"
              />
              <div class="flex items-center gap-1">
                {#each colorPresets as swatch (swatch)}
                  <button
                    type="button"
                    onclick={() => (editColor = swatch)}
                    aria-label={t('Select edit color ', 'Chọn màu chỉnh sửa ') + swatch}
                    class="w-4 h-4 rounded-full border {editColor === swatch
                      ? 'border-slate-900 dark:border-white scale-110'
                      : 'border-transparent'}"
                    style="background-color: {swatch}"
                  ></button>
                {/each}
              </div>
              <div class="flex gap-1.5">
                <button type="submit" disabled={busy} class="px-2 py-1 rounded bg-blue-600 text-white text-[11px]">{t("Save","Lưu")}</button>
                <button type="button" onclick={() => (editingProjectId = null)} class="px-2 py-1 rounded border border-slate-300 dark:border-slate-700 text-[11px]">{t("Cancel","Hủy")}</button>
              </div>
            </form>
          {:else}
            <div class="flex items-center justify-between gap-2 px-2.5 py-2">
              <button
                type="button"
                onclick={() => onSelectProject(project.id)}
                class="flex-1 min-w-0 flex items-center gap-2 text-left"
              >
                <span
                  class="w-2.5 h-2.5 rounded-full shrink-0"
                  style="background-color: {project.color || '#64748B'}"
                ></span>
                <span class="truncate font-medium {project.status === 'Archived' ? 'line-through text-slate-400' : ''}">
                  {project.title}
                </span>
              </button>
              <span class="text-[10px] text-slate-400 font-mono shrink-0">
                {project.taskCount}
              </span>
            </div>
            <div class="flex items-center justify-end gap-2 px-2.5 pb-1.5 text-[10px] text-slate-500">
              <button type="button" onclick={() => startEditProject(project)} class="hover:text-blue-600">{t("Edit","Chỉnh sửa")}</button>
              <button
                type="button"
                onclick={() =>
                  onUpdateProject(project.id, {
                    status: project.status === 'Active' ? 'Archived' : 'Active',
                  })}
                class="hover:text-amber-600"
              >
                {project.status === 'Active' ? t("Archive","Lưu trữ") : t("Restore","Khôi phục")}
              </button>
              <button
                type="button"
                onclick={() => onDeleteProject(project.id)}
                class="hover:text-red-600"
              >{t("Delete","Xóa")}</button>
            </div>
          {/if}
        </div>
      {/each}

      {#if visibleProjects.length === 0}
        <p class="text-xs text-slate-400 italic px-2 py-1">{t("No projects yet.","Chưa có dự án.")}</p>
      {/if}
    </div>

    <label class="flex items-center gap-2 pt-2 text-[11px] text-slate-500 cursor-pointer select-none">
      <input
        type="checkbox"
        checked={showArchived}
        onchange={onToggleShowArchived}
        class="rounded border-slate-300"
      />{t("Show archived projects","Hiện dự án đã lưu trữ")}</label>
  </div>
</aside>
