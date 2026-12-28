<script lang="ts">
  import { t, dateLocale, enumLabel } from '#lib/i18n.svelte.js';
  import DateTimeField from '#lib/components/DateTimeField.svelte';
  import TaskConversation from './TaskConversation.svelte';
  import { untrack } from 'svelte';
  import { generateTaskBreakdown } from '#lib/api/assistantApi.js';
  import type {
    ProjectDto,
    TaskBreakdownResponseDto,
    TaskChecklistItemDto,
    TaskItemDto,
    TaskItemStatus,
    TaskPriority,
    WorkspaceMemberDto,
  } from '#lib/api/types.js';
  import { workspaceSession } from '#lib/stores/session.svelte.js';
  import { toggleIndexSelection } from '#lib/utils/assistantHelpers.js';
  import {
    createTaskDraft,
    fromLocalDateTimeInput,
    parseTagInput,
    type TaskDraftFields,
  } from '#lib/utils/workspaceHelpers.js';

  interface Props {
    task: TaskItemDto | null;
    projects: ProjectDto[];
    members?: WorkspaceMemberDto[];
    readOnly?: boolean;
    busy?: boolean;
    error?: string | null;
    onRepeated?: () => Promise<void>;
    onClose: () => void;
    onSave: (
      taskId: string,
      patch: {
        title?: string;
        description?: string | null;
        status?: TaskItemStatus;
        priority?: TaskPriority;
        projectId?: string | null;
        assigneeUserId?: string | null;
        dueAt?: string | null;
        scheduledStartAt?: string | null;
        scheduledEndAt?: string | null;
        estimatedMinutes?: number | null;
        tags?: string[];
      }
    ) => Promise<TaskItemDto | null>;
    onDelete: (taskId: string) => Promise<void>;
    onAddChecklist: (taskId: string, title: string) => Promise<void>;
    onToggleChecklist: (taskId: string, itemId: string, isDone: boolean) => Promise<void>;
    onDeleteChecklist: (taskId: string, itemId: string) => Promise<void>;
    onReorderChecklist: (taskId: string, items: TaskChecklistItemDto[]) => Promise<void>;
    onApplyChecklistBatch?: (taskId: string, titles: string[]) => Promise<void>;
  }

  let {
    task,
    projects,
    members = [],
    readOnly = false,
    busy = false,
    error = null,
    onRepeated,
    onClose,
    onSave,
    onDelete,
    onAddChecklist,
    onToggleChecklist,
    onDeleteChecklist,
    onReorderChecklist,
    onApplyChecklistBatch,
  }: Props = $props();

  const initialDraft = untrack(() => createTaskDraft(task));
  let title = $state(initialDraft.title);
  let description = $state(initialDraft.description);
  let status = $state<TaskItemStatus>(initialDraft.status);
  let priority = $state<TaskPriority>(initialDraft.priority);
  let projectId = $state<string>(initialDraft.projectId);
  let assigneeUserId = $state<string>(initialDraft.assigneeUserId);
  let dueLocal = $state(initialDraft.dueLocal);
  let scheduledStartLocal = $state(initialDraft.scheduledStartLocal);
  let scheduledEndLocal = $state(initialDraft.scheduledEndLocal);
  let estimatedMinutesInput = $state<string | number | undefined>(initialDraft.estimatedMinutesInput);
  let tagsInput = $state(initialDraft.tagsInput);
  let newChecklistTitle = $state('');

  let aiBusy = $state(false);
  let aiError = $state<string | null>(null);
  let breakdownResult = $state<TaskBreakdownResponseDto | null>(null);
  let selectedSubtaskIndices = $state<number[]>([]);

  function applyDraft(next: TaskDraftFields) {
    title = next.title;
    description = next.description;
    status = next.status;
    priority = next.priority;
    projectId = next.projectId;
    assigneeUserId = next.assigneeUserId;
    dueLocal = next.dueLocal;
    scheduledStartLocal = next.scheduledStartLocal;
    scheduledEndLocal = next.scheduledEndLocal;
    estimatedMinutesInput = next.estimatedMinutesInput;
    tagsInput = next.tagsInput;
  }

  let completedChecklistCount = $derived(
    task ? task.checklistItems.filter((c) => c.isDone).length : 0
  );

  async function handleSaveSubmit(e: SubmitEvent) {
    e.preventDefault();
    if (!task || !title.trim() || readOnly) return;

    const estimateText = String(estimatedMinutesInput ?? '').trim();
    const estNum = estimateText ? Number(estimateText) : null;
    const savedTask = await onSave(task.id, {
      title: title.trim(),
      description: description.trim() || null,
      status,
      priority,
      projectId: projectId || null,
      assigneeUserId: assigneeUserId || null,
      dueAt: fromLocalDateTimeInput(dueLocal),
      scheduledStartAt: fromLocalDateTimeInput(scheduledStartLocal),
      scheduledEndAt: fromLocalDateTimeInput(scheduledEndLocal),
      estimatedMinutes: estNum !== null && Number.isFinite(estNum) ? Math.trunc(estNum) : null,
      tags: parseTagInput(tagsInput),
    });
    if (savedTask) {
      applyDraft(createTaskDraft(savedTask));
    }
  }

  async function handleAddChecklistSubmit(e: SubmitEvent) {
    e.preventDefault();
    if (!task || !newChecklistTitle.trim()) return;
    await onAddChecklist(task.id, newChecklistTitle.trim());
    newChecklistTitle = '';
  }

  async function moveChecklistItem(index: number, delta: -1 | 1) {
    if (!task) return;
    const targetIndex = index + delta;
    if (targetIndex < 0 || targetIndex >= task.checklistItems.length) return;
    const copy = [...task.checklistItems];
    const [moved] = copy.splice(index, 1);
    copy.splice(targetIndex, 0, moved);
    const reindexed = copy.map((item, idx) => ({ ...item, orderIndex: idx }));
    await onReorderChecklist(task.id, reindexed);
  }

  async function handleGenerateBreakdown() {
    if (!task) return;
    aiBusy = true;
    aiError = null;
    try {
      const res = await generateTaskBreakdown(task.id, 6);
      breakdownResult = res;
      selectedSubtaskIndices = res.subtasks.map((_, i) => i);
      await workspaceSession.refreshQuota();
    } catch (e) {
      aiError = e instanceof Error ? e.message : t("Unable to generate AI subtask breakdown.","Không tạo được các bước con bằng AI.");
    } finally {
      aiBusy = false;
    }
  }

  async function handleApplyBreakdownSuggestions() {
    if (!task || !breakdownResult || selectedSubtaskIndices.length === 0) return;
    const selectedSet = new Set(selectedSubtaskIndices);
    const chosenTitles = breakdownResult.subtasks
      .filter((_, idx) => selectedSet.has(idx))
      .map((s) => s.title);
    if (chosenTitles.length === 0) return;

    aiBusy = true;
    aiError = null;
    try {
      if (onApplyChecklistBatch) {
        await onApplyChecklistBatch(task.id, chosenTitles);
      } else {
        for (const t of chosenTitles) {
          await onAddChecklist(task.id, t);
        }
      }
      breakdownResult = null;
      selectedSubtaskIndices = [];
    } catch (e) {
      aiError = e instanceof Error ? e.message : t("Failed to add breakdown subtasks.","Không thêm được các bước công việc.");
    } finally {
      aiBusy = false;
    }
  }
</script>

{#if task}
  <section class="rounded-xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 sm:p-6 space-y-5">
    <div class="flex items-start justify-between gap-3 border-b border-slate-100 dark:border-slate-800 pb-3">
      <div>
        <div class="text-[11px] font-semibold uppercase tracking-wide text-blue-600">{t("Task details","Chi tiết công việc")}</div>
        <h3 class="text-base font-bold text-slate-900 dark:text-slate-100">{task.title}</h3>
      </div>
      <button
        type="button"
        onclick={onClose}
        class="px-2.5 py-1 text-xs rounded border border-slate-300 dark:border-slate-700 hover:bg-slate-100 dark:hover:bg-slate-800"
      >{t("Close","Đóng")}</button>
    </div>

    {#if error}
      <div class="p-2.5 rounded-lg bg-red-50 dark:bg-red-950/30 border border-red-200 dark:border-red-900 text-xs text-red-700 dark:text-red-400">
        {error}
      </div>
    {/if}

    {#if task.sourceDocumentCollectionId || task.sourceNoteId || task.sourceKnowledgeFactId}
      <div class="p-2.5 rounded-lg bg-indigo-50 dark:bg-indigo-950/30 border border-indigo-200 dark:border-indigo-900 text-xs flex flex-wrap items-center gap-2 text-indigo-800 dark:text-indigo-200">
        <span class="font-semibold">{t("Linked source:","Nguồn liên kết:")}</span>
        {#if task.sourceKnowledgeFactId}
          <span class="px-2 py-0.5 rounded bg-indigo-100 dark:bg-indigo-900/60 font-mono text-[10px]">{t("Action item","Công việc cần làm")}</span>
        {/if}
        {#if task.sourceDocumentCollectionId}
          <a
            href={`/documents?docId=${encodeURIComponent(task.sourceDocumentCollectionId)}`}
            class="underline hover:text-indigo-600"
          >
            {t("Open Source Document", "Mở tài liệu nguồn")} →
          </a>
        {/if}
        {#if task.sourceNoteId}
          <a href={`/notes?noteId=${encodeURIComponent(task.sourceNoteId)}`} class="underline hover:text-indigo-600">
            {t("Open Source Note", "Mở ghi chú nguồn")} →
          </a>
        {/if}
      </div>
    {/if}

    <form onsubmit={handleSaveSubmit} class="space-y-3 text-xs">
      <div>
        <label for="drawer-task-title" class="block font-medium text-slate-600 dark:text-slate-300 mb-1">{t("Title","Tiêu đề")}</label>
        <input
          id="drawer-task-title"
          type="text"
          bind:value={title}
          maxlength={300}
          required
          class="w-full px-3 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950"
        />
      </div>

      <div class="grid grid-cols-1 sm:grid-cols-3 gap-2.5">
        <div>
          <label for="drawer-task-status" class="block font-medium text-slate-600 dark:text-slate-300 mb-1">{t("Status","Trạng thái")}</label>
          <select
            id="drawer-task-status"
            bind:value={status}
            class="w-full px-2.5 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950"
          >
            <option value="Todo">{t("Todo","Cần làm")}</option>
            <option value="InProgress">{t("InProgress","Đang làm")}</option>
            <option value="Done">{t("Done","Hoàn thành")}</option>
            <option value="Archived">{t("Archived","Đã lưu trữ")}</option>
          </select>
        </div>

        <div>
          <label for="drawer-task-priority" class="block font-medium text-slate-600 dark:text-slate-300 mb-1">{t("Priority","Ưu tiên")}</label>
          <select
            id="drawer-task-priority"
            bind:value={priority}
            class="w-full px-2.5 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950"
          >
            <option value="Low">{t("Low","Thấp")}</option>
            <option value="Medium">{t("Medium","Trung bình")}</option>
            <option value="High">{t("High","Cao")}</option>
            <option value="Urgent">{t("Urgent","Khẩn cấp")}</option>
          </select>
        </div>

        <div>
          <label for="drawer-task-project" class="block font-medium text-slate-600 dark:text-slate-300 mb-1">{t("Project","Dự án")}</label>
          <select
            id="drawer-task-project"
            bind:value={projectId}
            disabled={readOnly}
            class="w-full px-2.5 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950 disabled:opacity-60"
          >
            <option value="">{t("No project","Không có dự án")}</option>
            {#each projects as proj (proj.id)}
              <option value={proj.id}>{proj.title}</option>
            {/each}
          </select>
        </div>
      </div>

      <div>
        <label for="drawer-task-assignee" class="block font-medium text-slate-600 dark:text-slate-300 mb-1">{t("Assignee","Người phụ trách")}</label>
        <select
          id="drawer-task-assignee"
          bind:value={assigneeUserId}
          disabled={readOnly}
          class="w-full px-2.5 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950 disabled:opacity-60"
        >
          <option value="">{t("Unassigned","Chưa giao")}</option>
          {#each members as member (member.userId)}
            <option value={member.userId}>{member.displayName} ({enumLabel(member.role)})</option>
          {/each}
        </select>
      </div>

      <div class="grid grid-cols-1 sm:grid-cols-2 gap-2.5">
        <div>
          <label for="drawer-task-due" class="block font-medium text-slate-600 dark:text-slate-300 mb-1">{t("Due Date","Hạn hoàn thành")}</label>
          <DateTimeField id="drawer-task-due" label={t("Due date","Hạn hoàn thành")} type="datetime-local" bind:value={dueLocal} />
        </div>
        <div>
          <label for="drawer-task-est" class="block font-medium text-slate-600 dark:text-slate-300 mb-1">{t("Estimated Minutes","Thời gian dự kiến (phút)")}</label>
          <input
            id="drawer-task-est"
            type="number"
            min={1}
            max={10080}
            bind:value={estimatedMinutesInput}
            placeholder={t("e.g. 45","Ví dụ: 45")}
            class="w-full px-2.5 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950"
          />
        </div>
      </div>

      <div class="grid grid-cols-1 sm:grid-cols-2 gap-2.5">
        <div>
          <label for="drawer-task-start" class="block font-medium text-slate-600 dark:text-slate-300 mb-1">{t("Scheduled Start","Bắt đầu dự kiến")}</label>
          <DateTimeField id="drawer-task-start" label={t('Scheduled start', 'Bắt đầu theo lịch')} type="datetime-local" bind:value={scheduledStartLocal} />
        </div>
        <div>
          <label for="drawer-task-end" class="block font-medium text-slate-600 dark:text-slate-300 mb-1">{t("Scheduled End","Kết thúc dự kiến")}</label>
          <DateTimeField id="drawer-task-end" min={scheduledStartLocal} label={t('Scheduled end', 'Kết thúc theo lịch')} type="datetime-local" bind:value={scheduledEndLocal} />
        </div>
      </div>

      <div>
        <label for="drawer-task-tags" class="block font-medium text-slate-600 dark:text-slate-300 mb-1">{t("Tags (comma-separated)","Nhãn (cách nhau bằng dấu phẩy)")}</label>
        <input
          id="drawer-task-tags"
          type="text"
          bind:value={tagsInput}
          placeholder={t("sprint-1, backend, planning","đợt 1, máy chủ, kế hoạch")}
          class="w-full px-3 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950"
        />
      </div>

      <div>
        <label for="drawer-task-desc" class="block font-medium text-slate-600 dark:text-slate-300 mb-1">{t("Description","Mô tả")}</label>
        <textarea
          id="drawer-task-desc"
          rows={3}
          bind:value={description}
          maxlength={8000}
          class="w-full px-3 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950"
        ></textarea>
      </div>

      <div class="flex items-center justify-between gap-2 pt-1">
        {#if readOnly}
          <span class="px-2.5 py-1 rounded-md bg-amber-50 dark:bg-amber-950/40 border border-amber-200 dark:border-amber-800 text-amber-800 dark:text-amber-200 font-medium">
            {t("Viewer role — read-only", "Quyền người xem · Chỉ đọc")}
          </span>
        {:else}
          <button
            type="submit"
            disabled={busy || !title.trim()}
            class="px-4 py-2 rounded-lg bg-blue-600 hover:bg-blue-700 text-white font-semibold disabled:opacity-50"
          >
            {busy ? t("Saving…","Đang lưu…") : t("Save Changes","Lưu thay đổi")}
          </button>
          <button
            type="button"
            onclick={() => onDelete(task.id)}
            disabled={busy}
            class="px-3 py-2 rounded-lg border border-red-300 dark:border-red-900 text-red-600 hover:bg-red-50 dark:hover:bg-red-950/30 font-medium"
          >{t("Delete Task","Xóa công việc")}</button>
        {/if}
      </div>
    </form>

    <!-- Checklist Section -->
    <div class="border-t border-slate-100 dark:border-slate-800 pt-4 space-y-3">
      <div class="flex items-center justify-between gap-2 text-xs">
        <h4 class="font-semibold text-slate-700 dark:text-slate-200">
          {t('Checklist', 'Danh sách kiểm tra')} ({completedChecklistCount}/{task.checklistItems.length})
        </h4>
        <button
          type="button"
          onclick={handleGenerateBreakdown}
          disabled={readOnly || busy || aiBusy}
          class="px-2.5 py-1 rounded-md bg-indigo-50 dark:bg-indigo-950/50 border border-indigo-200 dark:border-indigo-800 text-indigo-700 dark:text-indigo-300 hover:bg-indigo-100 dark:hover:bg-indigo-900/50 font-medium disabled:opacity-50"
        >
          {aiBusy ? t("Breaking down…","Đang chia nhỏ…") : '✨ AI Breakdown'}
        </button>
      </div>

      {#if aiError}
        <div class="p-2 rounded-lg bg-red-50 dark:bg-red-950/30 border border-red-200 dark:border-red-900 text-[11px] text-red-700 dark:text-red-400">
          {aiError}
        </div>
      {/if}

      {#if breakdownResult}
        <div class="p-3 rounded-lg bg-indigo-50/70 dark:bg-indigo-950/30 border border-indigo-200 dark:border-indigo-900 space-y-2 text-xs">
          <div class="flex items-center justify-between gap-2">
            <span class="font-semibold text-indigo-900 dark:text-indigo-200">
              {t('AI Suggested Subtasks', 'Công việc con do AI đề xuất')} ({selectedSubtaskIndices.length}/{breakdownResult.subtasks.length})
            </span>
            <span class="font-mono text-[10px] text-indigo-600 dark:text-indigo-400">
              {breakdownResult.usage.modelUsed} · {breakdownResult.usage.totalTokens} {t('tokens', 'token')}
            </span>
          </div>

          <div class="space-y-1">
            {#each breakdownResult.subtasks as sub, idx (`${idx}:${sub.title}`)}
              <label class="flex items-center gap-2 cursor-pointer">
                <input
                  type="checkbox"
                  checked={selectedSubtaskIndices.includes(idx)}
                  onchange={() => (selectedSubtaskIndices = toggleIndexSelection(selectedSubtaskIndices, idx))}
                  class="rounded border-indigo-300"
                />
                <span class="flex-1 text-slate-800 dark:text-slate-200">{sub.title}</span>
                {#if sub.estimatedMinutes}
                  <span class="font-mono text-[10px] text-slate-500">{sub.estimatedMinutes}m</span>
                {/if}
              </label>
            {/each}
          </div>

          <div class="flex items-center justify-end gap-2 pt-1">
            <button
              type="button"
              onclick={() => {
                breakdownResult = null;
                selectedSubtaskIndices = [];
              }}
              class="px-2.5 py-1 rounded border border-slate-300 dark:border-slate-700 text-[11px]"
            >{t("Dismiss","Đóng")}</button>
            <button
              type="button"
              onclick={handleApplyBreakdownSuggestions}
              disabled={busy || aiBusy || selectedSubtaskIndices.length === 0}
              class="px-3 py-1 rounded bg-indigo-600 hover:bg-indigo-700 text-white text-[11px] font-semibold disabled:opacity-50"
            >{t("Add Selected to Checklist","Thêm mục đã chọn vào danh sách")}</button>
          </div>
        </div>
      {/if}

      <div class="space-y-1.5">
        {#each task.checklistItems as item, idx (item.id)}
          <div class="flex items-center gap-2 px-2.5 py-1.5 rounded-lg border border-slate-100 dark:border-slate-800 bg-slate-50/70 dark:bg-slate-800/40 text-xs">
            <input
              type="checkbox"
              checked={item.isDone}
              disabled={readOnly || busy}
              onchange={() => onToggleChecklist(task.id, item.id, !item.isDone)}
              aria-label={t('Toggle ', 'Đánh dấu ') + item.title}
              class="rounded border-slate-300"
            />
            <span class="flex-1 {item.isDone ? 'line-through text-slate-400' : 'text-slate-800 dark:text-slate-200'}">
              {item.title}
            </span>
            <button
              type="button"
              onclick={() => moveChecklistItem(idx, -1)}
              disabled={readOnly || busy || idx === 0}
              aria-label={t("Move checklist item up", "Di chuyển mục lên")}
              class="px-1 text-slate-400 hover:text-slate-700 disabled:opacity-30"
            >
              ↑
            </button>
            <button
              type="button"
              onclick={() => moveChecklistItem(idx, 1)}
              disabled={readOnly || busy || idx === task.checklistItems.length - 1}
              aria-label={t("Move checklist item down", "Di chuyển mục xuống")}
              class="px-1 text-slate-400 hover:text-slate-700 disabled:opacity-30"
            >
              ↓
            </button>
            <button
              type="button"
              onclick={() => onDeleteChecklist(task.id, item.id)}
              disabled={readOnly || busy}
              aria-label={t('Remove ', 'Xóa ') + item.title}
              class="px-1 text-red-500 hover:text-red-700 disabled:opacity-30"
            >
              ×
            </button>
          </div>
        {/each}
      </div>

      {#if !readOnly}
        <form onsubmit={handleAddChecklistSubmit} class="flex gap-2">
          <input
            type="text"
            bind:value={newChecklistTitle}
            placeholder={t("Add checklist item...","Thêm mục kiểm tra...")}
            maxlength={300}
            aria-label={t("New checklist item", "Mục danh sách mới")}
            class="flex-1 px-2.5 py-1.5 text-xs rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950"
          />
          <button
            type="submit"
            disabled={busy || !newChecklistTitle.trim()}
            class="px-3 py-1.5 text-xs rounded-lg bg-slate-800 dark:bg-slate-700 text-white font-medium disabled:opacity-50"
          >{t("Add","Thêm")}</button>
        </form>
      {/if}
    </div>
    <TaskConversation {onRepeated} taskId={task.id} {members} {readOnly} />
  </section>
{/if}
