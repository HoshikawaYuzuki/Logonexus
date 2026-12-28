<script lang="ts">
  import { t, dateLocale, enumLabel } from '#lib/i18n.svelte.js';
  import type { ProcessingJobSummary } from '#lib/api/types.js';

  interface Props {
    jobs: ProcessingJobSummary[];
    activeJobId: string | null;
    onSelectJob: (jobId: string) => void;
  }

  let { jobs, activeJobId, onSelectJob }: Props = $props();

  function statusBadgeClasses(status: ProcessingJobSummary['status']): string {
    switch (status) {
      case 'Completed':
        return 'bg-emerald-100 text-emerald-800 dark:bg-emerald-950/60 dark:text-emerald-300';
      case 'Processing':
        return 'bg-indigo-100 text-indigo-800 dark:bg-indigo-950/60 dark:text-indigo-300';
      case 'Queued':
      case 'Created':
        return 'bg-blue-100 text-blue-800 dark:bg-blue-950/60 dark:text-blue-300';
      case 'Failed':
        return 'bg-red-100 text-red-800 dark:bg-red-950/60 dark:text-red-300';
      case 'Cancelled':
        return 'bg-slate-200 text-slate-700 dark:bg-slate-800 dark:text-slate-300';
    }
  }
</script>

<section class="rounded-xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-5 space-y-3">
  <div class="flex items-center justify-between">
    <h3 class="text-base font-semibold text-slate-900 dark:text-slate-100">{t("Processing jobs","Tiến trình xử lý")}</h3>
    <span class="text-xs text-slate-500">{jobs.length} {t('total', 'tổng cộng')}</span>
  </div>

  {#if jobs.length === 0}
    <p class="text-xs text-slate-500 py-4 text-center">
      {t("No jobs for this document yet. Use Document actions to extract knowledge or index it for search.","Tài liệu chưa có tiến trình. Dùng Thao tác tài liệu để trích xuất kiến thức hoặc lập chỉ mục.")}
    </p>
  {:else}
    <div class="overflow-x-auto">
      <table class="w-full min-w-[580px] text-left text-xs border-collapse">
        <thead>
          <tr class="border-b border-slate-200 dark:border-slate-800 text-slate-500 uppercase text-[11px]">
            <th class="py-2 pr-3">{t("Job Type","Loại tiến trình")}</th>
            <th class="py-2 pr-3">{t("Status","Trạng thái")}</th>
            <th class="py-2 pr-3">{t("Progress","Tiến độ")}</th>
            <th class="py-2 pr-3">{t("Model Used","Mô hình sử dụng")}</th>
            <th class="py-2 pr-3">{t("Tokens","Token")}</th>
            <th class="py-2 text-right">{t("Action","Thao tác")}</th>
          </tr>
        </thead>
        <tbody class="divide-y divide-slate-100 dark:divide-slate-800">
          {#each jobs as job (job.id)}
            <tr class={activeJobId === job.id ? 'bg-blue-50/50 dark:bg-blue-950/20' : ''}>
              <td class="py-2.5 pr-3 font-medium text-slate-800 dark:text-slate-200">
                {job.jobType}
              </td>
              <td class="py-2.5 pr-3">
                <span class="px-2 py-0.5 rounded-full text-[11px] font-medium {statusBadgeClasses(job.status)}">
                  {enumLabel(job.status)}
                </span>
              </td>
              <td class="py-2.5 pr-3 font-mono">
                {job.completedItems} / {job.totalItems}
              </td>
              <td class="py-2.5 pr-3 font-mono text-slate-600 dark:text-slate-400">
                {job.actualModel ?? t('Server-managed', 'Do máy chủ quản lý')}
              </td>
              <td class="py-2.5 pr-3 font-mono">
                {(job.totalTokens ?? 0).toLocaleString(dateLocale())}
              </td>
              <td class="py-2.5 text-right">
                <button
                  type="button"
                  onclick={() => onSelectJob(job.id)}
                  class="px-2.5 py-1 rounded-md text-xs font-medium {activeJobId === job.id
                    ? 'bg-blue-600 text-white'
                    : 'border border-slate-300 dark:border-slate-700 hover:bg-slate-50 dark:hover:bg-slate-800'}"
                >
                  {activeJobId === job.id ? t('Viewing', 'Đang xem') : t('Inspect', 'Xem chi tiết')}
                </button>
              </td>
            </tr>
          {/each}
        </tbody>
      </table>
    </div>
  {/if}
</section>
