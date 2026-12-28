<script lang="ts">
  import { untrack } from 'svelte';
  import { t, dateLocale, enumLabel } from '#lib/i18n.svelte.js';
  import Sparkles from '@lucide/svelte/icons/sparkles';
  import MessageSquare from '@lucide/svelte/icons/message-square';
  import ListChecks from '@lucide/svelte/icons/list-checks';
  import NotebookPen from '@lucide/svelte/icons/notebook-pen';
  import CalendarDays from '@lucide/svelte/icons/calendar-days';
  import { generateTaskBreakdown, summarizeNote } from '#lib/api/assistantApi.js';
  import { getLoginUrl } from '#lib/api/authApi.js';
  import { listDocuments } from '#lib/api/documentsApi.js';
  import { listNoteSummaries } from '#lib/api/notesApi.js';
  import { createTask, listTaskSummaries, listTasks, replaceTaskChecklists } from '#lib/api/tasksApi.js';
  import type {
    DocumentCollectionSummary,
    NoteDto,
    NoteSummarizeResponseDto,
    ProjectDto,
    SuggestedActionItemDto,
    TaskBreakdownResponseDto,
    TaskItemDto
  } from '#lib/api/types.js';
  import { listProjects } from '#lib/api/workspaceApi.js';
  import AiPlannerModal from '#lib/components/AiPlannerModal.svelte';
  import AiQuotaStatusPanel from '#lib/components/AiQuotaStatusPanel.svelte';
  import WorkspaceQaPanel from '#lib/components/WorkspaceQaPanel.svelte';
  import { workspaceSession } from '#lib/stores/session.svelte.js';
  import { toggleIndexSelection } from '#lib/utils/assistantHelpers.js';

  let activeTool = $state<'ask' | 'breakdown' | 'summary'>('ask');
  let workspace = $derived(workspaceSession.activeWorkspace);
  let projects = $state<ProjectDto[]>([]);
  let documents = $state<DocumentCollectionSummary[]>([]);
  let tasks = $state<TaskItemDto[]>([]);
  let notes = $state<import("#lib/api/notesApi.js").NoteSummaryDto[]>([]);
  let selectedTaskId = $state('');
  let selectedNoteId = $state('');

  let showPlannerModal = $state(false);
  let loadingData = $state(false);
  let assistantError = $state<string | null>(null);
  let assistantNotice = $state<string | null>(null);

  let breakdownBusy = $state(false);
  let breakdownResult = $state<TaskBreakdownResponseDto | null>(null);
  let selectedSubtasks = $state<number[]>([]);

  let summarizeBusy = $state(false);
  let summaryResult = $state<NoteSummarizeResponseDto | null>(null);
  let createdActionTaskIds = $state<Record<number, string>>({});

  let openTasks = $derived(tasks.filter((t) => t.status === 'Todo' || t.status === 'InProgress'));

  let contextRequest = 0;
  let disposed = false;
  let contextScope = '';
  let plannerTasks = $state<import('#lib/api/tasksApi.js').TaskSummaryDto[]>([]);
  async function openPlanner() {
    const ws = workspaceSession.activeWorkspaceId;
    const user = workspaceSession.user?.id;
    if (!ws || !user) return;
    loadingData = true;
    try {
      const items = await listTaskSummaries(ws);
      if (disposed || workspaceSession.user?.id !== user || workspaceSession.activeWorkspaceId !== ws) return;
      plannerTasks = items;
      showPlannerModal = true;
    } catch (e) {
      if (!disposed && workspaceSession.activeWorkspaceId === ws) assistantError = t('Could not load planner tasks.', 'Không tải được công việc để lập lịch.');
    } finally { if (!disposed && workspaceSession.activeWorkspaceId === ws) loadingData = false; }
  }
  async function reloadWorkspaceContext() {
    const userId = workspaceSession.user?.id;
    const workspaceId = workspaceSession.activeWorkspaceId;
    if (workspaceSession.loading || !userId || !workspaceId) return;
    const request = ++contextRequest;
    const active = () => !disposed && request === contextRequest &&
      workspaceSession.user?.id === userId && workspaceSession.activeWorkspaceId === workspaceId;
    loadingData = true;
    assistantError = null;
    try {
      const wsParam = { workspaceId };
      if (activeTool === 'ask') {
        await Promise.all([
          listProjects(wsParam).then(items => { if (active()) projects = items; }),
          listDocuments(workspaceId).then(items => { if (active()) documents = items; }),
        ]);
      } else if (activeTool === 'breakdown') {
        const items = await listTasks(wsParam);
        if (!active()) return;
        tasks = items;
        if (!items.some(item => item.id === selectedTaskId))
          selectedTaskId = (items.find(item => item.status === 'Todo' || item.status === 'InProgress') ?? items[0])?.id ?? '';
      } else {
        const items = await listNoteSummaries(workspaceId);
        if (!active()) return;
        notes = items;
        if (!items.some(item => item.id === selectedNoteId)) selectedNoteId = items[0]?.id ?? '';
      }
    } catch (e) {
      if (active()) assistantError = e instanceof Error ? e.message : t("Failed to load workspace items.","Không tải được nội dung không gian.");
    } finally {
      if (active()) loadingData = false;
    }
  }

  async function handleRunBreakdown() {
    if (!selectedTaskId) return;
    breakdownBusy = true;
    assistantError = null;
    assistantNotice = null;
    try {
      const res = await generateTaskBreakdown(selectedTaskId, 6);
      breakdownResult = res;
      selectedSubtasks = res.subtasks.map((_, i) => i);
      await workspaceSession.refreshQuota();
    } catch (e) {
      assistantError = e instanceof Error ? e.message : t("Failed to break down task.","Không chia nhỏ được công việc.");
    } finally {
      breakdownBusy = false;
    }
  }

  async function handleSaveBreakdownToChecklist() {
    if (!breakdownResult || selectedSubtasks.length === 0) return;
    const task = tasks.find((t) => t.id === breakdownResult!.taskItemId);
    if (!task) return;

    const chosenSet = new Set(selectedSubtasks);
    const chosenTitles = breakdownResult.subtasks
      .filter((_, idx) => chosenSet.has(idx))
      .map((s) => s.title);
    if (chosenTitles.length === 0) return;

    breakdownBusy = true;
    assistantError = null;
    try {
      const updated = await replaceTaskChecklists(task.id, [
        ...task.checklistItems.map((c, idx) => ({
          id: c.id,
          title: c.title,
          isDone: c.isDone,
          orderIndex: idx
        })),
        ...chosenTitles.map((title, idx) => ({
          title,
          isDone: false,
          orderIndex: task.checklistItems.length + idx
        }))
      ]);
      tasks = tasks.map((t) => (t.id === updated.id ? updated : t));
      breakdownResult = null;
      selectedSubtasks = [];
      assistantNotice = t(`Added ${chosenTitles.length} subtask(s) to checklist of '${updated.title}'.`, `Đã thêm ${chosenTitles.length} công việc con vào danh sách của '${updated.title}'.`);
    } catch (e) {
      assistantError = e instanceof Error ? e.message : t("Failed to save checklist items.","Không lưu được danh sách công việc.");
    } finally {
      breakdownBusy = false;
    }
  }

  async function handleRunSummarize() {
    if (!selectedNoteId) return;
    summarizeBusy = true;
    assistantError = null;
    assistantNotice = null;
    createdActionTaskIds = {};
    try {
      summaryResult = await summarizeNote(selectedNoteId);
      await workspaceSession.refreshQuota();
    } catch (e) {
      assistantError = e instanceof Error ? e.message : t("Failed to summarize note.","Không tóm tắt được ghi chú.");
    } finally {
      summarizeBusy = false;
    }
  }

  async function handleCreateActionTask(action: SuggestedActionItemDto, idx: number) {
    const sourceNote = notes.find((n) => n.id === summaryResult?.noteId);
    if (!sourceNote || createdActionTaskIds[idx]) return;

    summarizeBusy = true;
    assistantError = null;
    try {
      const created = await createTask({
        title: action.title,
        description: action.description ?? null,
        priority: action.priority,
        dueAt: action.suggestedDueDate ?? null,
        estimatedMinutes: action.estimatedMinutes ?? null,
        projectId: sourceNote.projectId ?? null,
        workspaceId: workspace?.id,
        sourceNoteId: sourceNote.id
      });
      tasks = [created, ...tasks];
      createdActionTaskIds = { ...createdActionTaskIds, [idx]: created.id };
      assistantNotice = t(`Created task '${created.title}' linked to note '${sourceNote.title}'.`, `Đã tạo công việc '${created.title}' liên kết với ghi chú '${sourceNote.title}'.`);
    } catch (e) {
      assistantError = e instanceof Error ? e.message : t("Failed to create task from note.","Không tạo được công việc từ ghi chú.");
    } finally {
      summarizeBusy = false;
    }
  }

  let canWrite = $derived(workspaceSession.canWriteActiveWorkspace);

  $effect(() => {
    const userId = workspaceSession.user?.id;
    const workspaceId = workspaceSession.activeWorkspaceId;
    activeTool;
    const ready = !workspaceSession.loading && userId && workspaceId;
    const key = ready ? `${userId}/${workspaceId}` : '';
    untrack(() => {
      if (contextScope !== key) {
        contextScope = key;
        projects = []; tasks = []; documents = []; notes = []; selectedTaskId = ''; selectedNoteId = ''; breakdownResult = null; summaryResult = null;
        showPlannerModal = false;
      }
      if (ready) void reloadWorkspaceContext();
      else { contextRequest++; loadingData = false; }
    });
    return () => { contextRequest++; };
  });
  $effect(() => () => { disposed = true; contextRequest++; });</script>

<div class="space-y-6">
  <div class="page-heading">
    <div>
      <h1 class="flex items-center gap-2"><Sparkles size={25} strokeWidth={1.7} /> {t("Assistant","Trợ lý")}</h1>
      <p class="text-xs text-slate-500">{t("Ask about your sources, break down tasks or summarize notes.","Hỏi về tài liệu, chia nhỏ công việc hoặc tóm tắt ghi chú.")}</p>
    </div>

    {#if workspaceSession.user}
      <button
        type="button"
        onclick={openPlanner}
        disabled={!canWrite || loadingData}
        class="btn-secondary inline-flex items-center gap-2"
      >
        <CalendarDays size={16} /> {t("Plan my schedule","Lập lịch cho tôi")}
      </button>
    {/if}
  </div>

  {#if workspaceSession.user}
    {#if !canWrite}
      <div
        class="p-3 rounded-lg bg-amber-50 dark:bg-amber-950/30 border border-amber-200 dark:border-amber-800 text-xs text-amber-800 dark:text-amber-200"
      >
        {t("Viewer role in","Quyền xem trong")} <strong>{workspace?.name ?? t('Team Workspace', 'Không gian nhóm')}</strong>{t(": AI assistant actions (Planner, Breakdown, Summarizer, Q&A) require Editor or Owner access.", ": Các chức năng trợ lý AI (lập lịch, chia nhỏ công việc, tóm tắt, hỏi đáp) yêu cầu quyền người chỉnh sửa hoặc chủ sở hữu.")}
      </div>
    {/if}
    <details class="surface p-4">
      <summary class="cursor-pointer text-sm font-medium text-slate-600"
        >{t("AI usage & daily allowance","Mức sử dụng và hạn mức AI hằng ngày")}</summary
      >
      <div class="mt-4">
        <AiQuotaStatusPanel
          quota={workspaceSession.quota}
          loading={workspaceSession.loading}
          error={workspaceSession.error}
          onRefresh={() => workspaceSession.refreshQuota()}
        />
      </div>
    </details>
    {#if assistantError}
      <div
        class="p-3 rounded-lg bg-red-50 dark:bg-red-950/30 border border-red-200 dark:border-red-900 text-xs text-red-700 dark:text-red-400"
      >
        {assistantError}
      </div>
    {/if}

    {#if assistantNotice}
      <div
        class="p-3 rounded-lg bg-emerald-50 dark:bg-emerald-950/30 border border-emerald-200 dark:border-emerald-900 text-xs text-emerald-700 dark:text-emerald-300"
      >
        {assistantNotice}
      </div>
    {/if}

    <nav class="flex flex-wrap gap-2 border-b border-slate-200 pb-3" aria-label={t("Assistant tools","Công cụ trợ lý")}>
      <button
        type="button"
        class:chosen={activeTool === 'ask'}
        class="tool-tab"
        onclick={() => (activeTool = 'ask')}><MessageSquare size={17} /> {t("Ask your workspace","Hỏi không gian làm việc")}</button
      >
      <button
        type="button"
        class:chosen={activeTool === 'breakdown'}
        class="tool-tab"
        onclick={() => (activeTool = 'breakdown')}><ListChecks size={17} /> {t("Break down a task","Chia nhỏ công việc")}</button
      >
      <button
        type="button"
        class:chosen={activeTool === 'summary'}
        class="tool-tab"
        onclick={() => (activeTool = 'summary')}><NotebookPen size={17} /> {t("Summarize a note","Tóm tắt ghi chú")}</button
      >
    </nav>
    {#if loadingData}<p class="text-sm text-slate-500" role="status">{t("Loading workspace sources…","Đang tải nguồn thông tin…")}</p>{/if}
    <div class:hidden={activeTool !== 'ask'}>
      <WorkspaceQaPanel
        workspaceId={workspace?.id}
        {projects}
        {documents}
        onQuotaChanged={() => workspaceSession.refreshQuota()}
      />
    </div>
    <div class="space-y-5 text-sm">
      <div class:hidden={activeTool !== 'breakdown'}>
        <!-- Task Breakdown Card -->
        <section
          class="rounded-xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-5 shadow-sm space-y-3"
        >
          <div>
            <h2 class="text-sm font-bold text-slate-900 dark:text-slate-100">{t("AI Task Breakdown","AI chia nhỏ công việc")}</h2>
            <p class="text-slate-500">
              {t("Generate step-by-step subtasks and approve them into your checklist.","Tạo các bước thực hiện và duyệt vào danh sách việc cần làm.")}
            </p>
          </div>

          <div class="flex flex-wrap gap-2">
            <select
              bind:value={selectedTaskId}
              aria-label={t("Select task for AI breakdown","Chọn công việc để chia nhỏ bằng AI")}
              class="flex-1 min-w-0 w-full sm:w-auto px-2.5 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950"
            >
              {#each openTasks as t (t.id)}
                <option value={t.id}>{t.title} ({enumLabel(t.priority)})</option>
              {:else}
                <option value="">{t("No open tasks available","Không có công việc đang mở")}</option>
              {/each}
            </select>
            <button
              type="button"
              onclick={handleRunBreakdown}
              disabled={!canWrite || breakdownBusy || !selectedTaskId}
              class="px-3.5 py-1.5 rounded-lg bg-indigo-600 hover:bg-indigo-700 text-white font-semibold disabled:opacity-50"
            >
              {breakdownBusy ? t('Running…', 'Đang xử lý…') : t('Generate Subtasks', 'Tạo công việc con')}
            </button>
          </div>

          {#if breakdownResult}
            <div
              class="p-3 rounded-lg bg-indigo-50/60 dark:bg-indigo-950/25 border border-indigo-200 dark:border-indigo-900 space-y-2"
            >
              <div
                class="flex justify-between font-mono text-[10px] text-indigo-600 dark:text-indigo-400"
              >
                <span>{breakdownResult.subtasks.length} {t("subtask(s) suggested", "công việc con được đề xuất")}</span>
                <span
                  >{breakdownResult.usage.modelUsed} · {breakdownResult.usage.totalTokens} {t("tokens", "token")}</span
                >
              </div>
              {#each breakdownResult.subtasks as sub, idx (`${idx}:${sub.title}`)}
                <label class="flex items-center gap-2 cursor-pointer">
                  <input
                    type="checkbox"
                    checked={selectedSubtasks.includes(idx)}
                    onchange={() => (selectedSubtasks = toggleIndexSelection(selectedSubtasks, idx))}
                    class="rounded border-indigo-300"
                  />
                  <span class="flex-1">{sub.title}</span>
                  {#if sub.estimatedMinutes}
                    <span class="font-mono text-[10px] text-slate-500">{sub.estimatedMinutes}m</span>
                  {/if}
                </label>
              {/each}
              <div class="pt-1 flex justify-end">
                <button
                  type="button"
                  onclick={handleSaveBreakdownToChecklist}
                  disabled={breakdownBusy || selectedSubtasks.length === 0}
                  class="px-3 py-1.5 rounded bg-emerald-600 hover:bg-emerald-700 text-white font-semibold disabled:opacity-50"
                >
                  {t("Save to Task Checklist","Lưu vào danh sách công việc")}
                </button>
              </div>
            </div>
          {/if}
        </section>
      </div>
      <div class:hidden={activeTool !== 'summary'}>
        <!-- Note Summarizer Card -->
        <section
          class="rounded-xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-5 shadow-sm space-y-3"
        >
          <div>
            <h2 class="text-sm font-bold text-slate-900 dark:text-slate-100">{t("AI Note Summarizer","AI tóm tắt ghi chú")}</h2>
            <p class="text-slate-500">
              {t("Summarize Markdown notes and convert extracted action items into tasks.","Tóm tắt ghi chú Markdown và chuyển nội dung hành động thành công việc.")}
            </p>
          </div>

          <div class="flex flex-wrap gap-2">
            <select
              bind:value={selectedNoteId}
              aria-label={t("Select note to summarize","Chọn ghi chú để tóm tắt")}
              class="flex-1 min-w-0 w-full sm:w-auto px-2.5 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950"
            >
              {#each notes as n (n.id)}
                <option value={n.id}>{n.title}</option>
              {:else}
                <option value="">{t("No Markdown notes available","Chưa có ghi chú Markdown")}</option>
              {/each}
            </select>
            <button
              type="button"
              onclick={handleRunSummarize}
              disabled={!canWrite || summarizeBusy || !selectedNoteId}
              class="px-3.5 py-1.5 rounded-lg bg-indigo-600 hover:bg-indigo-700 text-white font-semibold disabled:opacity-50"
            >
              {summarizeBusy ? t('Summarizing…', 'Đang tóm tắt…') : t('Summarize Note', 'Tóm tắt ghi chú')}
            </button>
          </div>

          {#if summaryResult}
            <div
              class="p-3 rounded-lg bg-indigo-50/60 dark:bg-indigo-950/25 border border-indigo-200 dark:border-indigo-900 space-y-2"
            >
              <div
                class="flex justify-between font-mono text-[10px] text-indigo-600 dark:text-indigo-400"
              >
                <span>{t("Summary","Tóm tắt")}</span>
                <span>{summaryResult.usage.modelUsed} · {summaryResult.usage.totalTokens} {t("tokens", "token")}</span>
              </div>
              <p class="text-slate-800 dark:text-slate-200">{summaryResult.summary}</p>
              {#if summaryResult.suggestedActionItems.length > 0}
                <div class="space-y-1 pt-1 border-t border-indigo-200/70 dark:border-indigo-900">
                  {#each summaryResult.suggestedActionItems as action, aIdx (`${aIdx}:${action.title}`)}
                    <div class="flex items-center justify-between gap-2 py-1">
                      <span class="truncate flex-1">{action.title}</span>
                      {#if createdActionTaskIds[aIdx]}
                        <a
                          href={`/tasks?taskId=${encodeURIComponent(createdActionTaskIds[aIdx])}`}
                          class="text-emerald-600 font-semibold shrink-0 hover:underline"
                        >
                          {t("View Task →","Xem công việc →")}
                        </a>
                      {:else}
                        <button
                          type="button"
                          onclick={() => handleCreateActionTask(action, aIdx)}
                          disabled={summarizeBusy}
                          class="px-2 py-0.5 rounded bg-indigo-600 text-white text-[11px] shrink-0"
                        >
                          {t("+ Task", "+ Công việc")}
                        </button>
                      {/if}
                    </div>
                  {/each}
                </div>
              {/if}
            </div>
          {/if}
        </section>
      </div>
    </div>
  {:else if !workspaceSession.loading}
    <div
      class="rounded-xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-6 text-center space-y-3"
    >
      <p class="text-xs text-slate-500">
        {t("Sign in with Google to access AI Planner, Breakdown, Summarizer, and your daily AI allowance.","Đăng nhập Google để dùng tính năng lập lịch, chia nhỏ công việc, tóm tắt và hạn mức AI hằng ngày.")}
      </p>
      <a
        href={getLoginUrl('/assistant')}
        class="inline-block px-4 py-2 rounded-lg bg-blue-600 text-white text-xs font-semibold"
      >
        {t("Sign in with Google","Đăng nhập Google")}
      </a>
    </div>
  {/if}
</div>

{#if showPlannerModal}
  <AiPlannerModal
    workspaceId={workspace?.id}
    tasks={plannerTasks}
    defaultCreateCalendarEvents={true}
    onClose={() => (showPlannerModal = false)}
    onApplied={async (res) => {
      assistantNotice = t(`Applied ${res.appliedCount} planned schedule block(s).`, `Đã áp dụng ${res.appliedCount} khung giờ đã lập.`);
      await reloadWorkspaceContext();
    }}
  />
{/if}

<style>
  .tool-tab {
    display: inline-flex;
    align-items: center;
    gap: 0.5rem;
    border-radius: 0.5rem;
    padding: 0.7rem 1rem;
    color: var(--muted);
    font-size: 0.875rem;
    font-weight: 500;
  }
  .tool-tab:hover {
    background: var(--soft);
  }
  .tool-tab.chosen {
    color: var(--accent);
    background: var(--tint);
  }
</style>
