<script lang="ts">
  import { t, dateLocale } from '#lib/i18n.svelte.js';
  import DateTimeField from '#lib/components/DateTimeField.svelte';
  import { untrack } from 'svelte';
  import { SvelteMap } from 'svelte/reactivity';
  import { applyPlannedSchedule, planSchedule } from '#lib/api/assistantApi.js';
  import type {
    ApplyScheduleResponseDto,
    PlanScheduleResponseDto,
    TaskItemDto,
  } from '#lib/api/types.js';
  import { workspaceSession } from '#lib/stores/session.svelte.js';
  import {
    buildPlannerIsoBounds,
    formatBlockTimeRange,
    getDefaultPlannerDates,
    isValidWorkHoursRange,
    toggleStringSelection,
  } from '#lib/utils/assistantHelpers.js';

  interface Props {
    workspaceId?: string;
    tasks: Pick<TaskItemDto, 'id' | 'title'>[];
    defaultCreateCalendarEvents?: boolean;
    onClose: () => void;
    onApplied: (result: ApplyScheduleResponseDto) => Promise<void> | void;
  }

  let {
    workspaceId,
    tasks,
    defaultCreateCalendarEvents = true,
    onClose,
    onApplied,
  }: Props = $props();

  const defaults = getDefaultPlannerDates();
  let dateFrom = $state(defaults.dateFrom);
  let dateTo = $state(defaults.dateTo);
  let workHoursStart = $state('09:00');
  let workHoursEnd = $state('17:00');
  let createCalendarEvents = $state(untrack(() => defaultCreateCalendarEvents));

  let planResult = $state<PlanScheduleResponseDto | null>(null);
  let selectedTaskIds = $state<string[]>([]);
  let planningBusy = $state(false);
  let applyingBusy = $state(false);
  let error = $state<string | null>(null);

  let taskTitleLookup = $derived.by(() => {
    const map = new SvelteMap<string, string>();
    for (const t of tasks) map.set(t.id, t.title);
    return map;
  });

  async function handleGeneratePlan(e: SubmitEvent) {
    e.preventDefault();
    error = null;

    const bounds = buildPlannerIsoBounds(dateFrom, dateTo);
    if (!bounds) {
      error = t("Choose a valid date range where End Date is on or after Start Date.","Chọn ngày kết thúc bằng hoặc sau ngày bắt đầu.");
      return;
    }

    if (!isValidWorkHoursRange(workHoursStart, workHoursEnd)) {
      error = t("Work end time must be later than start time (HH:mm).","Giờ kết thúc phải sau giờ bắt đầu (HH:mm).");
      return;
    }

    planningBusy = true;
    try {
      const res = await planSchedule({
        workspaceId,
        dateFrom: bounds.dateFromIso,
        dateTo: bounds.dateToIso,
        workHoursStart,
        workHoursEnd,
      });
      planResult = res;
      selectedTaskIds = res.suggestedBlocks.map((b) => b.taskItemId);
      await workspaceSession.refreshQuota();
    } catch (err) {
      error = err instanceof Error ? err.message : t("Unable to generate schedule plan.","Không tạo được lịch đề xuất.");
    } finally {
      planningBusy = false;
    }
  }

  async function handleApplySelected() {
    if (!planResult || selectedTaskIds.length === 0) return;
    const selectedSet = new Set(selectedTaskIds);
    const blocksToApply = planResult.suggestedBlocks
      .filter((b) => selectedSet.has(b.taskItemId))
      .map((b) => ({
        taskItemId: b.taskItemId,
        startAt: b.startAt,
        endAt: b.endAt,
        title: b.title,
        createCalendarEvent: createCalendarEvents,
      }));

    if (blocksToApply.length === 0) return;

    applyingBusy = true;
    error = null;
    try {
      const applied = await applyPlannedSchedule({
        workspaceId: planResult.workspaceId,
        createCalendarEvents,
        blocks: blocksToApply,
      });
      await onApplied(applied);
      onClose();
    } catch (err) {
      error = err instanceof Error ? err.message : t("Unable to apply selected schedule blocks.","Không áp dụng được khung giờ đã chọn.");
    } finally {
      applyingBusy = false;
    }
  }
</script>

<div
  class="fixed inset-0 z-50 bg-slate-950/50 flex items-center justify-center p-4"
  role="dialog"
  aria-modal="true"
  aria-labelledby="ai-planner-modal-title"
>
  <div class="w-full max-w-2xl max-h-[90vh] overflow-y-auto rounded-2xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 sm:p-6 shadow-xl space-y-5 text-sm">
    <div class="flex items-start justify-between gap-3 border-b border-slate-100 dark:border-slate-800 pb-3">
      <div>
        <div class="text-[11px] font-semibold uppercase tracking-wide text-indigo-600">
          {t("AI planner","AI lập lịch")}
        </div>
        <h2 id="ai-planner-modal-title" class="text-base font-bold text-slate-900 dark:text-slate-100">
          {t("Find time for your priorities","Sắp xếp thời gian cho việc ưu tiên")}
        </h2>
      </div>
      <button
        type="button"
        onclick={onClose}
        disabled={planningBusy || applyingBusy}
        class="px-2.5 py-1 rounded border border-slate-300 dark:border-slate-700 hover:bg-slate-100 dark:hover:bg-slate-800"
      >
        {t("Close","Đóng")}
      </button>
    </div>

    {#if error}
      <div class="p-3 rounded-lg bg-red-50 dark:bg-red-950/30 border border-red-200 dark:border-red-900 text-red-700 dark:text-red-400">
        {error}
      </div>
    {/if}

    <form onsubmit={handleGeneratePlan} class="space-y-3">
      <div class="grid grid-cols-1 sm:grid-cols-4 gap-3">
        <div>
          <label for="planner-date-from" class="block font-medium text-slate-600 dark:text-slate-300 mb-1">
            {t("Date From","Từ ngày")}
          </label>
          <DateTimeField id="planner-date-from" type="date" label={t('planner date from', 'Ngày bắt đầu')} bind:value={dateFrom} required />
        </div>
        <div>
          <label for="planner-date-to" class="block font-medium text-slate-600 dark:text-slate-300 mb-1">
            {t("Date To","Đến ngày")}
          </label>
          <DateTimeField id="planner-date-to" type="date" label={t('planner date to', 'Ngày kết thúc')} bind:value={dateTo} required />
        </div>
        <div>
          <label for="planner-hours-start" class="block font-medium text-slate-600 dark:text-slate-300 mb-1">
            {t("Work Start","Giờ làm bắt đầu")}
          </label>
          <DateTimeField id="planner-hours-start" type="time" label={t('planner hours start', 'Giờ bắt đầu')} bind:value={workHoursStart} required />
        </div>
        <div>
          <label for="planner-hours-end" class="block font-medium text-slate-600 dark:text-slate-300 mb-1">
            {t("Work End","Giờ làm kết thúc")}
          </label>
          <DateTimeField id="planner-hours-end" type="time" label={t('planner hours end', 'Giờ kết thúc')} bind:value={workHoursEnd} required />
        </div>
      </div>

      <div class="flex flex-wrap items-center justify-between gap-3 pt-1">
        <label class="flex items-center gap-2 cursor-pointer text-slate-600 dark:text-slate-300">
          <input
            type="checkbox"
            bind:checked={createCalendarEvents}
            class="rounded border-slate-300"
          />
          {t("Add selected blocks to my calendar","Thêm khung giờ đã chọn vào lịch")}
        </label>

        <button
          type="submit"
          disabled={planningBusy || applyingBusy}
          class="px-4 py-2 rounded-lg bg-indigo-600 hover:bg-indigo-700 text-white font-semibold disabled:opacity-50"
        >
          {planningBusy ? t("Generating Draft…","Đang tạo bản nháp…") : planResult ? t("Try again","Thử lại") : t("Generate plan","Tạo kế hoạch")}
        </button>
      </div>
    </form>

    {#if planResult}
      <div class="border-t border-slate-100 dark:border-slate-800 pt-4 space-y-3">
        <div class="p-3 rounded-lg bg-indigo-50/80 dark:bg-indigo-950/30 border border-indigo-200 dark:border-indigo-900 space-y-1">
          <div class="flex flex-wrap items-center justify-between gap-2">
            <span class="font-semibold text-indigo-900 dark:text-indigo-200">{t("Your suggested schedule","Lịch được đề xuất")}</span>

          </div>
          <p class="text-slate-700 dark:text-slate-300">{planResult.summary}</p>
        </div>

        {#if planResult.suggestedBlocks.length === 0}
          <p class="text-slate-500 italic py-2">
            {t("No suggested time blocks were returned for this window. Nothing was modified in your workspace.","Chưa có khung giờ phù hợp trong khoảng này. Không gian làm việc chưa thay đổi.")}
          </p>
        {:else}
          <div class="space-y-2">
            <div class="flex items-center justify-between">
              <span class="font-semibold text-slate-700 dark:text-slate-200">
                {t("Suggested Blocks (","Khung giờ đề xuất (")}{selectedTaskIds.length}/{planResult.suggestedBlocks.length} {t('selected', 'đã chọn')})
              </span>
              <span class="text-[11px] text-slate-400">{t("Preview only until you click Apply","Chỉ xem trước cho đến khi bấm Áp dụng")}</span>
            </div>

            <div class="space-y-2 max-h-64 overflow-y-auto pr-1">
              {#each planResult.suggestedBlocks as block (block.taskItemId)}
                {@const isChecked = selectedTaskIds.includes(block.taskItemId)}
                <label class="flex items-start gap-2.5 p-2.5 rounded-lg border cursor-pointer transition-colors {isChecked
                  ? 'border-indigo-400 bg-indigo-50/40 dark:bg-indigo-950/20'
                  : 'border-slate-200 dark:border-slate-800'}">
                  <input
                    type="checkbox"
                    checked={isChecked}
                    onchange={() => (selectedTaskIds = toggleStringSelection(selectedTaskIds, block.taskItemId))}
                    class="mt-0.5 rounded border-slate-300"
                  />
                  <div class="flex-1 min-w-0 space-y-0.5">
                    <div class="flex flex-wrap items-center justify-between gap-2">
                      <span class="font-semibold text-slate-900 dark:text-slate-100">{block.title}</span>
                      <span class="font-mono text-[11px] text-indigo-700 dark:text-indigo-300 shrink-0">
                        {formatBlockTimeRange(block.startAt, block.endAt)}
                      </span>
                    </div>
                    <p class="text-[11px] text-slate-500 dark:text-slate-400">{block.reason}</p>
                  </div>
                </label>
              {/each}
            </div>
          </div>
        {/if}

        {#if planResult.unscheduledTaskIds.length > 0}
          <div class="p-2.5 rounded-lg bg-amber-50 dark:bg-amber-950/20 border border-amber-200 dark:border-amber-900/50 text-[11px] text-amber-800 dark:text-amber-300">
            <span class="font-semibold">{t("Unscheduled (","Chưa xếp lịch (")}{planResult.unscheduledTaskIds.length}):</span>
            {planResult.unscheduledTaskIds
              .map((id) => taskTitleLookup.get(id) ?? id)
              .join(', ')}
          </div>
        {/if}

        {#if planResult.suggestedBlocks.length > 0}
          <div class="flex items-center justify-end gap-2 pt-2 border-t border-slate-100 dark:border-slate-800">
            <button
              type="button"
              onclick={onClose}
              disabled={applyingBusy}
              class="px-3.5 py-2 rounded-lg border border-slate-300 dark:border-slate-700"
            >
              {t("Cancel","Hủy")}
            </button>
            <button
              type="button"
              onclick={handleApplySelected}
              disabled={applyingBusy || selectedTaskIds.length === 0}
              class="px-4 py-2 rounded-lg bg-emerald-600 hover:bg-emerald-700 text-white font-semibold disabled:opacity-50"
            >
              {applyingBusy
                ? t('Applying…', 'Đang áp dụng…')
                : t(`Apply Selected (${selectedTaskIds.length})`, `Áp dụng mục đã chọn (${selectedTaskIds.length})`)}
            </button>
          </div>
        {/if}
      </div>
    {/if}
  </div>
</div>
