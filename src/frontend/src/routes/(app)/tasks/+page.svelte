<script lang="ts">
  import { loadWorkspaceTasks } from "#lib/api/navigationData.js";
  import { t, dateLocale, enumLabel } from '#lib/i18n.svelte.js';
  import DateTimeField from '#lib/components/DateTimeField.svelte';
  import { afterNavigate, replaceState } from '$app/navigation';
  import { tick, untrack } from 'svelte';
  import Plus from '@lucide/svelte/icons/plus';
  import { page } from '$app/state';
  import { getLoginUrl } from '#lib/api/authApi.js';
  import {
    addChecklistItem,
    createTask,
    deleteChecklistItem,
    deleteTask,
    listTasks,
    replaceTaskChecklists,
    updateChecklistItem,
    updateTask,
  } from '#lib/api/tasksApi.js';
  import type {
    ApplyScheduleResponseDto,
    ProjectDto,
    ProjectStatus,
    TaskChecklistItemDto,
    TaskItemDto,
    TaskItemStatus,
    TaskPriority,
    WorkspaceMemberDto,
  } from '#lib/api/types.js';
  import {
    createProject,
    deleteProject,
    listProjects,
    listWorkspaceMembers,
    updateProject,
    updateWorkspace,
  } from '#lib/api/workspaceApi.js';
  import AiPlannerModal from '#lib/components/AiPlannerModal.svelte';
  import ProjectSidebar from '#lib/components/ProjectSidebar.svelte';
  import TaskDetailDrawer from '#lib/components/TaskDetailDrawer.svelte';
  import { workspaceSession } from '#lib/stores/session.svelte.js';
  import {
    fromLocalDateTimeInput,
    groupTasksByStatus,
    nextOrderIndexForStatus,
    toDateKey,
  } from '#lib/utils/workspaceHelpers.js';

  let workspace = $derived(workspaceSession.activeWorkspace);
  let projects = $state<ProjectDto[]>([]);
  let tasks = $state<TaskItemDto[]>([]);
  let members = $state<WorkspaceMemberDto[]>([]);
  let selectedProjectId = $state<string | null>(null);
  let showArchivedProjects = $state(false);
  let showArchivedTasks = $state(false);
  let selectedTaskId = $state<string | null>(null);

  let viewMode = $state<'kanban' | 'list'>('kanban');
  let searchQuery = $state('');
  let priorityFilter = $state<'ALL' | TaskPriority>('ALL');
  let assigneeFilter = $state<string>('ALL');
  let dueFilter = $state<'all' | 'overdue' | 'today'>('all');

  let quickTitle = $state('');
  let showQuickCreate = $state(false);
  let handledCreateUrl = $state('');
  let quickPriority = $state<TaskPriority>('Medium');
  let quickAssigneeUserId = $state<string>('');
  let quickDueLocal = $state('');

  let canWrite = $derived(workspaceSession.canWriteActiveWorkspace);

  let loadingData = $state(false);
  let busy = $state(false);
  let actionError = $state<string | null>(null);
  let drawerError = $state<string | null>(null);
  let showPlannerModal = $state(false);
  let draggedTaskId = $state<string | null>(null);
  let dragOverColumn = $state<TaskItemStatus | null>(null);

  const priorityBadgeClass: Record<TaskPriority, string> = {
    Low: 'bg-slate-100 text-slate-600 dark:bg-slate-800 dark:text-slate-300',
    Medium: 'bg-blue-100 text-blue-700 dark:bg-blue-950/60 dark:text-blue-300',
    High: 'bg-amber-100 text-amber-800 dark:bg-amber-950/60 dark:text-amber-300',
    Urgent: 'bg-red-100 text-red-700 dark:bg-red-950/60 dark:text-red-300',
  };

  let filteredTasks = $derived.by(() => {
    const q = searchQuery.trim().toLowerCase();
    const todayKey = toDateKey(new Date());
    const nowMs = Date.now();

    return tasks.filter((t) => {
      if (selectedProjectId && t.projectId !== selectedProjectId) return false;
      if (priorityFilter !== 'ALL' && t.priority !== priorityFilter) return false;
      if (assigneeFilter === 'UNASSIGNED' && t.assigneeUserId) return false;
      if (assigneeFilter !== 'ALL' && assigneeFilter !== 'UNASSIGNED' && t.assigneeUserId !== assigneeFilter) return false;
      if (!showArchivedTasks && t.status === 'Archived') return false;

      if (dueFilter === 'overdue') {
        if (!t.dueAt || t.status === 'Done' || t.status === 'Archived') return false;
        if (new Date(t.dueAt).getTime() >= nowMs) return false;
      } else if (dueFilter === 'today') {
        if (!t.dueAt) return false;
        if (toDateKey(new Date(t.dueAt)) !== todayKey) return false;
      }

      if (q) {
        const hay = `${t.title} ${t.description ?? ''} ${t.assigneeDisplayName ?? ''} ${t.tags.join(' ')}`.toLowerCase();
        if (!hay.includes(q)) return false;
      }

      return true;
    });
  });

  let groupedTasks = $derived(groupTasksByStatus(filteredTasks));
  let selectedTask = $derived(tasks.find((t) => t.id === selectedTaskId) ?? null);
  let visibleColumns = $derived<TaskItemStatus[]>(
    showArchivedTasks ? ['Todo', 'InProgress', 'Done', 'Archived'] : ['Todo', 'InProgress', 'Done']
  );

  let contextRequest = 0;
  let disposed = false;
  let contextScope = '';
  async function reloadWorkspace() {
    const userId = workspaceSession.user?.id;
    const workspaceId = workspaceSession.activeWorkspaceId;
    if (workspaceSession.loading || !userId || !workspaceId) return;
    const request = ++contextRequest;
    const active = () => !disposed && request === contextRequest &&
      workspaceSession.user?.id === userId && workspaceSession.activeWorkspaceId === workspaceId;
    loadingData = true;
    actionError = null;
    try {
      const wsParam = { workspaceId };
      void listProjects(wsParam).then(items => {
        if (!active()) return;
        projects = items;
        if (selectedProjectId && !items.some(p => p.id === selectedProjectId)) selectedProjectId = null;
      }).catch(() => { if (active()) actionError = t('Could not load projects.', 'Không tải được dự án.'); });
      void listWorkspaceMembers(workspaceId).then(items => {
        if (!active()) return;
        members = items;
        if (assigneeFilter !== 'ALL' && assigneeFilter !== 'UNASSIGNED' && !items.some(m => m.userId === assigneeFilter)) assigneeFilter = 'ALL';
        if (quickAssigneeUserId && !items.some(m => m.userId === quickAssigneeUserId)) quickAssigneeUserId = '';
      }).catch(() => { if (active()) members = []; });
      const taskList = await loadWorkspaceTasks(userId, workspaceId);
      if (!active()) return;
      tasks = taskList;
      if (selectedTaskId && !taskList.some(t => t.id === selectedTaskId)) selectedTaskId = null;

      const requestedTaskId = page.url.searchParams.get('taskId');
      if (requestedTaskId && taskList.some((t) => t.id === requestedTaskId)) {
        selectTask(requestedTaskId);
      }
    } catch (e) {
      if (active()) actionError = e instanceof Error ? e.message : t("Failed to load workspace tasks.","Không tải được công việc.");
    } finally {
      if (active()) loadingData = false;
    }
  }

  async function handleQuickCreateTask(e: SubmitEvent) {
    e.preventDefault();
    if (!quickTitle.trim() || !canWrite) return;
    busy = true;
    actionError = null;
    try {
      const created = await createTask({
        title: quickTitle.trim(),
        priority: quickPriority,
        status: 'Todo',
        projectId: selectedProjectId,
        workspaceId: workspace?.id,
        assigneeUserId: quickAssigneeUserId || null,
        dueAt: fromLocalDateTimeInput(quickDueLocal),
        orderIndex: nextOrderIndexForStatus(tasks, 'Todo'),
      });
      tasks = [...tasks, created];
      quickTitle = '';
      quickAssigneeUserId = '';
      quickDueLocal = '';
      selectTask(created.id);
      await refreshProjectsOnly();
    } catch (e) {
      actionError = e instanceof Error ? e.message : t("Failed to create task.","Không tạo được công việc.");
    } finally {
      busy = false;
    }
  }

  async function refreshProjectsOnly() {
    projects = await listProjects(workspace ? { workspaceId: workspace.id } : undefined);
  }

  async function handleMoveTaskStatus(task: TaskItemDto, nextStatus: TaskItemStatus) {
    if (task.status === nextStatus || !canWrite) return;
    actionError = null;
    try {
      const updated = await updateTask(task.id, {
        status: nextStatus,
        orderIndex: nextOrderIndexForStatus(tasks, nextStatus),
      });
      tasks = tasks.map((t) => (t.id === updated.id ? updated : t));
      await refreshProjectsOnly();
    } catch (e) {
      actionError = e instanceof Error ? e.message : t("Failed to update task status.","Không cập nhật được trạng thái.");
    }
  }

  function selectTask(taskId: string | null) {
    selectedTaskId = taskId;
    drawerError = null;
  }

  async function handleSaveTaskDetail(
    taskId: string,
    patch: Parameters<typeof updateTask>[1]
  ): Promise<TaskItemDto | null> {
    busy = true;
    drawerError = null;
    try {
      const updated = await updateTask(taskId, patch);
      tasks = tasks.map((t) => (t.id === updated.id ? updated : t));
      await refreshProjectsOnly();
      return updated;
    } catch (e) {
      drawerError = e instanceof Error ? e.message : t("Failed to save task changes.","Không lưu được thay đổi công việc.");
      return null;
    } finally {
      busy = false;
    }
  }

  async function handleDeleteTask(taskId: string) {
    busy = true;
    drawerError = null;
    try {
      await deleteTask(taskId);
      tasks = tasks.filter((t) => t.id !== taskId);
      if (selectedTaskId === taskId) selectTask(null);
      await refreshProjectsOnly();
    } catch (e) {
      drawerError = e instanceof Error ? e.message : t("Failed to delete task.","Không xóa được công việc.");
    } finally {
      busy = false;
    }
  }

  async function handleAddChecklist(taskId: string, title: string) {
    busy = true;
    drawerError = null;
    try {
      const createdItem = await addChecklistItem(taskId, { title });
      tasks = tasks.map((t) =>
        t.id === taskId ? { ...t, checklistItems: [...t.checklistItems, createdItem] } : t
      );
    } catch (e) {
      drawerError = e instanceof Error ? e.message : t("Failed to add checklist item.","Không thêm được mục kiểm tra.");
    } finally {
      busy = false;
    }
  }

  async function handleToggleChecklist(taskId: string, itemId: string, isDone: boolean) {
    busy = true;
    drawerError = null;
    try {
      const updatedItem = await updateChecklistItem(taskId, itemId, { isDone });
      tasks = tasks.map((t) =>
        t.id === taskId
          ? {
              ...t,
              checklistItems: t.checklistItems.map((c) => (c.id === itemId ? updatedItem : c)),
            }
          : t
      );
    } catch (e) {
      drawerError = e instanceof Error ? e.message : t("Failed to update checklist item.","Không cập nhật được mục kiểm tra.");
    } finally {
      busy = false;
    }
  }

  async function handleDeleteChecklist(taskId: string, itemId: string) {
    busy = true;
    drawerError = null;
    try {
      await deleteChecklistItem(taskId, itemId);
      tasks = tasks.map((t) =>
        t.id === taskId
          ? { ...t, checklistItems: t.checklistItems.filter((c) => c.id !== itemId) }
          : t
      );
    } catch (e) {
      drawerError = e instanceof Error ? e.message : t("Failed to delete checklist item.","Không xóa được mục kiểm tra.");
    } finally {
      busy = false;
    }
  }

  async function handleReorderChecklist(taskId: string, items: TaskChecklistItemDto[]) {
    busy = true;
    drawerError = null;
    try {
      const updatedTask = await replaceTaskChecklists(
        taskId,
        items.map((item, idx) => ({
          id: item.id,
          title: item.title,
          isDone: item.isDone,
          orderIndex: idx,
        }))
      );
      tasks = tasks.map((t) => (t.id === updatedTask.id ? updatedTask : t));
    } catch (e) {
      drawerError = e instanceof Error ? e.message : t("Failed to reorder checklist.","Không sắp xếp được danh sách kiểm tra.");
    } finally {
      busy = false;
    }
  }

  async function handleApplyBreakdownChecklist(taskId: string, titles: string[]) {
    const target = tasks.find((t) => t.id === taskId);
    if (!target || titles.length === 0) return;

    busy = true;
    drawerError = null;
    try {
      const combined = [
        ...target.checklistItems.map((c, idx) => ({
          id: c.id,
          title: c.title,
          isDone: c.isDone,
          orderIndex: idx,
        })),
        ...titles.map((title, idx) => ({
          title,
          isDone: false,
          orderIndex: target.checklistItems.length + idx,
        })),
      ];
      const updatedTask = await replaceTaskChecklists(taskId, combined);
      tasks = tasks.map((t) => (t.id === updatedTask.id ? updatedTask : t));
    } catch (e) {
      drawerError = e instanceof Error ? e.message : t("Failed to save suggested checklist items.","Không lưu được các mục được đề xuất.");
    } finally {
      busy = false;
    }
  }

  async function handlePlannerApplied(res: ApplyScheduleResponseDto) {
    const byId = new Map(res.updatedTasks.map((t) => [t.id, t]));
    tasks = tasks.map((t) => byId.get(t.id) ?? t);
    await refreshProjectsOnly();
  }

  async function handleRenameWorkspace(name: string) {
    if (!workspace) return;
    busy = true;
    actionError = null;
    try {
      const updated = await updateWorkspace(workspace.id, name);
      workspaceSession.workspaces = workspaceSession.workspaces.map((item) => item.id === updated.id ? updated : item);
    } catch (e) {
      actionError = e instanceof Error ? e.message : t("Failed to rename workspace.","Không đổi được tên không gian.");
    } finally {
      busy = false;
    }
  }

  async function handleCreateProject(payload: {
    title: string;
    color?: string | null;
    description?: string | null;
  }) {
    busy = true;
    actionError = null;
    try {
      const created = await createProject({
        ...payload,
        workspaceId: workspace?.id,
      });
      projects = [...projects, created];
    } catch (e) {
      actionError = e instanceof Error ? e.message : t("Failed to create project.","Không tạo được dự án.");
    } finally {
      busy = false;
    }
  }

  async function handleUpdateProject(
    projectId: string,
    payload: {
      title?: string;
      color?: string | null;
      description?: string | null;
      status?: ProjectStatus;
    }
  ) {
    busy = true;
    actionError = null;
    try {
      const updated = await updateProject(projectId, payload);
      projects = projects.map((p) => (p.id === updated.id ? updated : p));
      tasks = tasks.map((t) =>
        t.projectId === updated.id
          ? { ...t, projectTitle: updated.title, projectColor: updated.color }
          : t
      );
    } catch (e) {
      actionError = e instanceof Error ? e.message : t("Failed to update project.","Không cập nhật được dự án.");
    } finally {
      busy = false;
    }
  }

  async function handleDeleteProject(projectId: string) {
    busy = true;
    actionError = null;
    try {
      await deleteProject(projectId);
      projects = projects.filter((p) => p.id !== projectId);
      if (selectedProjectId === projectId) selectedProjectId = null;
      tasks = tasks.map((t) =>
        t.projectId === projectId ? { ...t, projectId: null, projectTitle: null, projectColor: null } : t
      );
    } catch (e) {
      actionError = e instanceof Error ? e.message : t("Failed to delete project.","Không xóa được dự án.");
    } finally {
      busy = false;
    }
  }

  async function handleColumnDrop(targetStatus: TaskItemStatus) {
    dragOverColumn = null;
    if (!draggedTaskId) return;
    const task = tasks.find((t) => t.id === draggedTaskId);
    draggedTaskId = null;
    if (!task) return;
    await handleMoveTaskStatus(task, targetStatus);
  }

  $effect(() => {
    const userId = workspaceSession.user?.id;
    const workspaceId = workspaceSession.activeWorkspaceId;
    const ready = !workspaceSession.loading && userId && workspaceId;
    const key = ready ? `${userId}/${workspaceId}` : '';
    untrack(() => {
      if (contextScope !== key) {
        contextScope = key;
        projects = []; tasks = []; members = []; selectedProjectId = null; selectedTaskId = null; showQuickCreate = false;
        showPlannerModal = false;
      }
      if (ready) void reloadWorkspace();
      else { contextRequest++; loadingData = false; }
    });
    return () => { contextRequest++; };
  });
  $effect(() => () => { disposed = true; contextRequest++; });
  afterNavigate(() => {
    const requestedTaskId = page.url.searchParams.get('taskId');
    if (requestedTaskId && tasks.some((t) => t.id === requestedTaskId) && selectedTaskId !== requestedTaskId) {
      selectTask(requestedTaskId);
    }
  });
  $effect(() => {
    const request = page.url.searchParams.get('new');
    const requestKey = page.url.href;
    if (request === '1' && canWrite && workspaceSession.user && handledCreateUrl !== requestKey) {
      handledCreateUrl = requestKey;
      showQuickCreate = true;
      const url = new URL(page.url.href); url.searchParams.delete('new'); replaceState(url, page.state);
      void tick().then(() => document.getElementById('task-create-form')?.scrollIntoView({ block: 'center' }));
    }
    if (request !== '1') handledCreateUrl = '';
  });
</script>

<div class="work-page space-y-6">
  <div class="page-heading">
    <div>
      <h1 class="text-xl font-bold">{t("Tasks","Công việc")}</h1>
      <p class="text-xs text-slate-500">{t("Tasks, projects and deadlines.","Công việc, dự án và thời hạn.")}</p>
    </div>
    {#if workspaceSession.user}
      <div class="flex flex-wrap items-center gap-2 text-xs">
        <button type="button" class="btn-primary" disabled={!canWrite} onclick={() => { showQuickCreate = !showQuickCreate; if (showQuickCreate) void tick().then(() => document.getElementById('task-create-form')?.scrollIntoView({ block: 'center', behavior: 'smooth' })); }}><Plus size={16} /> {showQuickCreate ? t("Close form","Đóng biểu mẫu") : t("New task","Tạo công việc")}</button>
        <div class="inline-flex rounded-lg border border-slate-300 dark:border-slate-700 overflow-hidden">
          <button
            type="button"
            onclick={() => (viewMode = 'kanban')}
            class="px-3 py-1.5 font-medium {viewMode === 'kanban'
              ? 'bg-blue-600 text-white'
              : 'bg-white dark:bg-slate-900 text-slate-600 dark:text-slate-300'}"
          >{t("Kanban","Bảng trạng thái")}</button>
          <button
            type="button"
            onclick={() => (viewMode = 'list')}
            class="px-3 py-1.5 font-medium {viewMode === 'list'
              ? 'bg-blue-600 text-white'
              : 'bg-white dark:bg-slate-900 text-slate-600 dark:text-slate-300'}"
          >{t("List","Danh sách")}</button>
        </div>
        <button
          type="button"
          onclick={() => (showPlannerModal = true)}
          disabled={!canWrite}
          class="px-3 py-1.5 rounded-lg bg-indigo-600 hover:bg-indigo-700 text-white font-semibold disabled:opacity-50"
        >{t("Plan with AI","Lập lịch bằng AI")}</button>
        <button
          type="button"
          onclick={reloadWorkspace}
          disabled={loadingData}
          class="px-3 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 hover:bg-slate-100 dark:hover:bg-slate-800 disabled:opacity-50"
        >
          {loadingData ? t("Loading…","Đang tải…") : t("Refresh","Làm mới")}
        </button>
      </div>
    {/if}
  </div>

  {#if !workspaceSession.loading && !workspaceSession.user}
    <div class="rounded-xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-8 text-center space-y-3">
      <p class="text-sm text-slate-600 dark:text-slate-300">{t("Sign in with Google to manage workspace projects, tasks, and checklists.","Đăng nhập để quản lý dự án, công việc và danh sách kiểm tra.")}</p>
      <a
        href={getLoginUrl('/tasks')}
        class="inline-block px-4 py-2 rounded-lg bg-blue-600 hover:bg-blue-700 text-white text-xs font-semibold"
      >{t("Sign in with Google","Đăng nhập bằng Google")}</a>
    </div>
  {:else if workspaceSession.user}
    {#if actionError}
      <div class="p-3 rounded-lg bg-red-50 dark:bg-red-950/30 border border-red-200 dark:border-red-900 text-xs text-red-700 dark:text-red-400">
        {actionError}
      </div>
    {/if}

    <div class="grid grid-cols-4 gap-5 items-start">
      <div class="col-span-1">
        <div>
        <ProjectSidebar
          {workspace}
          {projects}
          {selectedProjectId}
          showArchived={showArchivedProjects}
          {busy}
          onSelectProject={(id) => (selectedProjectId = id)}
          onToggleShowArchived={() => (showArchivedProjects = !showArchivedProjects)}
          onRenameWorkspace={handleRenameWorkspace}
          onCreateProject={handleCreateProject}
          onUpdateProject={handleUpdateProject}
          onDeleteProject={handleDeleteProject}
        />
        </div>
      </div>

      <div class="col-span-3 space-y-4">
        {#if !canWrite}
          <div class="p-3 rounded-lg bg-amber-50 dark:bg-amber-950/30 border border-amber-200 dark:border-amber-800 text-xs text-amber-800 dark:text-amber-200">{t("Viewer access in","Quyền chỉ xem trong")}<strong>{workspace?.name ?? t("Team Workspace","Không gian nhóm")}</strong>{t(": you can inspect tasks, projects, and filters, but creating, editing, or AI scheduling requires Editor or Owner role.", ": Bạn có thể xem công việc, dự án và bộ lọc. Tạo, chỉnh sửa hoặc lập lịch bằng AI yêu cầu quyền người chỉnh sửa hoặc chủ sở hữu.")}
          </div>
        {:else if showQuickCreate}
          <!-- Quick Add Task -->
          <form
            id="task-create-form"
            onsubmit={handleQuickCreateTask}
            class="rounded-xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 shadow-sm flex flex-wrap gap-2.5 items-center text-xs"
          >
            <input
              type="text"
              bind:value={quickTitle}
              placeholder={t("What needs to get done?","Bạn cần làm gì?")}
              maxlength={300}
              aria-label={t("New task title","Tên công việc mới")}
              class="flex-1 min-w-0 px-3 py-2 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950"
              required
            />
            <select
              bind:value={quickPriority}
              aria-label={t("New task priority","Ưu tiên công việc mới")}
              class="px-2.5 py-2 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950"
            >
              <option value="Low">{t("Low","Thấp")}</option>
              <option value="Medium">{t("Medium","Trung bình")}</option>
              <option value="High">{t("High","Cao")}</option>
              <option value="Urgent">{t("Urgent","Khẩn cấp")}</option>
            </select>
            {#if members.length > 0}
              <select
                bind:value={quickAssigneeUserId}
                aria-label={t("New task assignee","Người phụ trách mới")}
                class="px-2.5 py-2 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950"
              >
                <option value="">{t("Unassigned","Chưa giao")}</option>
                {#each members as member (member.userId)}
                  <option value={member.userId}>{member.displayName}</option>
                {/each}
              </select>
            {/if}
            <DateTimeField label={t("New task due date","Hạn hoàn thành công việc mới")} type="datetime-local" bind:value={quickDueLocal} />
            <button
              type="submit"
              disabled={busy || !quickTitle.trim()}
              class="px-4 py-2 rounded-lg bg-blue-600 hover:bg-blue-700 text-white font-semibold disabled:opacity-50"
            >
              {t("+ Add Task", "+ Thêm công việc")}
            </button>
          </form>
        {/if}

        <!-- Filters Toolbar -->
        <div class="task-filters surface flex flex-wrap items-center gap-2.5 p-3 text-xs">
          <input
            type="search"
            bind:value={searchQuery}
            placeholder={t("Search tasks, assignees & tags...","Tìm công việc, người phụ trách và nhãn...")}
            aria-label={t("Search tasks","Tìm công việc")}
            class="flex-1 min-w-0 px-3 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-900"
          />
          <select
            bind:value={priorityFilter}
            aria-label={t("Filter by priority", "Lọc theo mức ưu tiên")}
            class="px-2.5 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-900"
          >
            <option value="ALL">{t("All priorities","Mọi mức ưu tiên")}</option>
            <option value="Urgent">{t("Urgent","Khẩn cấp")}</option>
            <option value="High">{t("High","Cao")}</option>
            <option value="Medium">{t("Medium","Trung bình")}</option>
            <option value="Low">{t("Low","Thấp")}</option>
          </select>
          <select
            bind:value={assigneeFilter}
            aria-label={t("Filter by assignee", "Lọc theo người được giao")}
            class="px-2.5 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-900"
          >
            <option value="ALL">{t("All assignees","Mọi người phụ trách")}</option>
            <option value="UNASSIGNED">{t("Unassigned","Chưa giao")}</option>
            {#each members as member (member.userId)}
              <option value={member.userId}>{member.displayName}</option>
            {/each}
          </select>
          <select
            bind:value={dueFilter}
            aria-label={t("Filter by due preset", "Lọc theo thời hạn")}
            class="px-2.5 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-900"
          >
            <option value="all">{t("All dates","Mọi ngày")}</option>
            <option value="overdue">{t("Overdue","Quá hạn")}</option>
            <option value="today">{t("Due today","Đến hạn hôm nay")}</option>
          </select>
          <label class="flex items-center gap-1.5 text-slate-600 dark:text-slate-300 cursor-pointer">
            <input type="checkbox" bind:checked={showArchivedTasks} class="rounded border-slate-300" />{t("Show archived","Hiện mục lưu trữ")}</label>
        </div>

        {#if viewMode === 'kanban'}
          <div class="grid grid-cols-1 md:grid-cols-3 gap-4">
            {#each visibleColumns as columnStatus (columnStatus)}
              <div
                role="region"
                aria-label={`${t("Column", "Cột")} ${enumLabel(columnStatus)}`}
                ondragover={(e) => {
                  e.preventDefault();
                  dragOverColumn = columnStatus;
                }}
                ondragleave={() => {
                  if (dragOverColumn === columnStatus) dragOverColumn = null;
                }}
                ondrop={(e) => {
                  e.preventDefault();
                  void handleColumnDrop(columnStatus);
                }}
                class="rounded-xl border p-3.5 space-y-3 min-h-[260px] transition-colors {dragOverColumn === columnStatus
                  ? 'border-blue-500 bg-blue-50/40 dark:bg-blue-950/20'
                  : 'border-slate-200 dark:border-slate-800 bg-slate-50/80 dark:bg-slate-900/60'}"
              >
                <div class="flex items-center justify-between text-xs font-semibold text-slate-700 dark:text-slate-200">
                  <span>{columnStatus === 'InProgress' ? t("In Progress","Đang làm") : columnStatus}</span>
                  <span class="px-2 py-0.5 rounded-full bg-white dark:bg-slate-800 text-[11px] font-mono">
                    {groupedTasks[columnStatus].length}
                  </span>
                </div>

                <div role="list" class="space-y-2.5">
                  {#each groupedTasks[columnStatus] as task (task.id)}
                    {@const doneCount = task.checklistItems.filter((c) => c.isDone).length}
                    <div
                      role="listitem"
                      draggable={canWrite}
                      ondragstart={() => (draggedTaskId = task.id)}
                      ondragend={() => {
                        draggedTaskId = null;
                        dragOverColumn = null;
                      }}
                      class="task-card rounded-lg border p-4 bg-white dark:bg-slate-900 shadow-xs space-y-2 text-xs cursor-grab {selectedTaskId === task.id
                        ? 'border-blue-500 ring-1 ring-blue-500'
                        : 'border-slate-200 dark:border-slate-800'}"
                    >
                      <div class="flex items-start justify-between gap-2">
                        <button
                          type="button"
                          onclick={() => selectTask(task.id)}
                          class="text-left font-semibold text-slate-900 dark:text-slate-100 hover:text-blue-600 leading-snug"
                        >
                          {task.title}
                        </button>
                        <span class="px-1.5 py-0.5 rounded text-[10px] font-semibold shrink-0 {priorityBadgeClass[task.priority]}">
                          {enumLabel(task.priority)}
                        </span>
                      </div>

                      {#if task.projectTitle || task.assigneeDisplayName || task.dueAt || task.checklistItems.length > 0}
                        <div class="flex flex-wrap items-center gap-1.5 text-[10px] text-slate-500">
                          {#if task.projectTitle}
                            <span class="inline-flex items-center gap-1 px-1.5 py-0.5 rounded bg-slate-100 dark:bg-slate-800">
                              <span
                                class="w-1.5 h-1.5 rounded-full"
                                style="background-color: {task.projectColor || '#64748B'}"
                              ></span>
                              {task.projectTitle}
                            </span>
                          {/if}
                          {#if task.assigneeDisplayName}
                            <span class="px-1.5 py-0.5 rounded bg-indigo-50 dark:bg-indigo-950/50 text-indigo-700 dark:text-indigo-300 font-medium">
                              @{task.assigneeDisplayName}
                            </span>
                          {/if}
                          {#if task.dueAt}
                            <span class="px-1.5 py-0.5 rounded bg-amber-50 dark:bg-amber-950/50 text-amber-700 dark:text-amber-300 font-mono">
                              {t("Due", "Hạn")} {task.dueAt.slice(0, 10)}
                            </span>
                          {/if}
                          {#if task.checklistItems.length > 0}
                            <span class="px-1.5 py-0.5 rounded bg-slate-100 dark:bg-slate-800 font-mono">
                              ✓ {doneCount}/{task.checklistItems.length}
                            </span>
                          {/if}
                        </div>
                      {/if}

                      {#if task.tags.length > 0}
                        <div class="flex flex-wrap gap-1">
                          {#each task.tags.slice(0, 3) as tag (tag)}
                            <span class="px-1.5 py-0.5 rounded bg-blue-50 dark:bg-blue-950/40 text-blue-600 dark:text-blue-300 text-[10px]">
                              #{tag}
                            </span>
                          {/each}
                        </div>
                      {/if}

                      <div class="flex items-center justify-between pt-1 border-t border-slate-100 dark:border-slate-800 text-[10px]">
                        <button
                          type="button"
                          onclick={() => selectTask(task.id)}
                          class="text-blue-600 hover:underline font-medium"
                        >{t("Details","Chi tiết")}</button>
                        <div class="flex gap-1">
                          {#if canWrite && task.status !== 'Todo'}
                            <button
                              type="button"
                              onclick={() => handleMoveTaskStatus(task, 'Todo')}
                              class="px-1.5 py-0.5 rounded border border-slate-200 dark:border-slate-700 hover:bg-slate-100 dark:hover:bg-slate-800"
                            >{t("Todo","Cần làm")}</button>
                          {/if}
                          {#if canWrite && task.status !== 'InProgress'}
                            <button
                              type="button"
                              onclick={() => handleMoveTaskStatus(task, 'InProgress')}
                              class="px-1.5 py-0.5 rounded border border-slate-200 dark:border-slate-700 hover:bg-slate-100 dark:hover:bg-slate-800"
                            >{t("Doing","Đang làm")}</button>
                          {/if}
                          {#if canWrite && task.status !== 'Done'}
                            <button
                              type="button"
                              onclick={() => handleMoveTaskStatus(task, 'Done')}
                              class="px-1.5 py-0.5 rounded border border-emerald-300 text-emerald-700 dark:text-emerald-300 hover:bg-emerald-50 dark:hover:bg-emerald-950/30"
                            >{t("Done","Hoàn thành")}</button>
                          {/if}
                        </div>
                      </div>
                    </div>
                  {/each}
                  {#if groupedTasks[columnStatus].length === 0}
                    <p class="text-[11px] text-slate-400 italic text-center py-6">{t("Drop tasks here","Thả công việc vào đây")}</p>
                  {/if}
                </div>
              </div>
            {/each}
          </div>
        {:else}
          <div class="rounded-xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 overflow-x-auto">
            <table class="w-full text-left text-xs">
              <thead class="border-b border-slate-200 dark:border-slate-800 text-slate-500">
                <tr>
                  <th class="px-4 py-2.5">{t("Title","Tiêu đề")}</th>
                  <th class="px-4 py-2.5">{t("Status","Trạng thái")}</th>
                  <th class="px-4 py-2.5">{t("Priority","Ưu tiên")}</th>
                  <th class="px-4 py-2.5">{t("Project","Dự án")}</th>
                  <th class="px-4 py-2.5">{t("Assignee","Người phụ trách")}</th>
                  <th class="px-4 py-2.5">{t("Due","Thời hạn")}</th>
                  <th class="px-4 py-2.5">{t("Checklist","Danh sách kiểm tra")}</th>
                </tr>
              </thead>
              <tbody class="divide-y divide-slate-100 dark:divide-slate-800">
                {#each filteredTasks as task (task.id)}
                  <tr class="hover:bg-slate-50 dark:hover:bg-slate-800/40">
                    <td class="px-4 py-2.5 font-medium">
                      <button
                        type="button"
                        onclick={() => selectTask(task.id)}
                        class="hover:text-blue-600 text-left"
                      >
                        {task.title}
                      </button>
                    </td>
                    <td class="px-4 py-2.5">
                      <select
                        value={task.status}
                        disabled={!canWrite}
                        onchange={(e) =>
                          handleMoveTaskStatus(task, e.currentTarget.value as TaskItemStatus)}
                        aria-label={`${t("Change status for", "Đổi trạng thái cho")} ${task.title}`}
                        class="px-2 py-1 rounded border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950 disabled:opacity-60"
                      >
                        <option value="Todo">{t("Todo","Cần làm")}</option>
                        <option value="InProgress">{t("InProgress","Đang làm")}</option>
                        <option value="Done">{t("Done","Hoàn thành")}</option>
                        <option value="Archived">{t("Archived","Đã lưu trữ")}</option>
                      </select>
                    </td>
                    <td class="px-4 py-2.5">
                      <span class="px-1.5 py-0.5 rounded text-[10px] font-semibold {priorityBadgeClass[task.priority]}">
                        {enumLabel(task.priority)}
                      </span>
                    </td>
                    <td class="px-4 py-2.5 text-slate-500">{task.projectTitle ?? '—'}</td>
                    <td class="px-4 py-2.5 text-slate-500">{task.assigneeDisplayName ?? t("Unassigned","Chưa giao")}</td>
                    <td class="px-4 py-2.5 font-mono text-slate-500">
                      {task.dueAt ? task.dueAt.slice(0, 10) : '—'}
                    </td>
                    <td class="px-4 py-2.5 font-mono text-slate-500">
                      {task.checklistItems.filter((c) => c.isDone).length}/{task.checklistItems.length}
                    </td>
                  </tr>
                {:else}
                  <tr>
                    <td colspan={7} class="px-4 py-6 text-center text-slate-400 italic">{t("No matching tasks found.","Không có công việc phù hợp.")}</td>
                  </tr>
                {/each}
              </tbody>
            </table>
          </div>
        {/if}

        {#if selectedTask}
          {#key selectedTask.id}
            <TaskDetailDrawer
              onRepeated={reloadWorkspace}
              task={selectedTask}
              {projects}
              {members}
              readOnly={!canWrite}
              {busy}
              error={drawerError}
              onClose={() => selectTask(null)}
              onSave={handleSaveTaskDetail}
              onDelete={handleDeleteTask}
              onAddChecklist={handleAddChecklist}
              onToggleChecklist={handleToggleChecklist}
              onDeleteChecklist={handleDeleteChecklist}
              onReorderChecklist={handleReorderChecklist}
              onApplyChecklistBatch={handleApplyBreakdownChecklist}
            />
          {/key}
        {/if}
      </div>
    </div>
  {/if}
</div>

{#if showPlannerModal}
  <AiPlannerModal
    workspaceId={workspace?.id}
    {tasks}
    defaultCreateCalendarEvents={true}
    onClose={() => (showPlannerModal = false)}
    onApplied={handlePlannerApplied}
  />
{/if}

<style>
  .work-page { min-width: 0; }
  .task-card button { min-height: 36px; }
  .task-card button:first-child { font-size: 13px; }
  .task-filters input[type='search'] { flex: 1 1 100%; width: 100%; }
  #task-create-form input[aria-label='New task title'] { flex: 1 1 100%; width: 100%; }
  #task-create-form { scroll-margin-top: 90px; }
</style>
