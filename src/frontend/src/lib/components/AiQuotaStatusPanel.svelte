<script lang="ts">
  import { t, dateLocale } from '#lib/i18n.svelte.js';
  import type { AssistantQuotaDto } from '#lib/api/types.js';

  interface Props {
    quota: AssistantQuotaDto | null;
    loading?: boolean;
    error?: string | null;
    onRefresh?: () => Promise<void> | void;
  }

  let { quota, loading = false, error = null, onRefresh }: Props = $props();

  let requestPct = $derived(
    quota ? Math.min(100, Math.round((quota.dailyRequestsUsed / Math.max(1, quota.dailyRequestsLimit)) * 100)) : 0
  );
  let tokenPct = $derived(
    quota ? Math.min(100, Math.round((quota.dailyTokensUsed / Math.max(1, quota.dailyTokensLimit)) * 100)) : 0
  );
</script>

<section class="rounded-xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-6 shadow-sm space-y-4">
  <div class="flex flex-wrap items-center justify-between gap-3">
    <div>
      <h3 class="text-base font-semibold text-slate-900 dark:text-slate-100">
        {t('Your AI allowance', 'Hạn mức AI của bạn')}
      </h3>
      <p class="text-sm text-slate-500 dark:text-slate-400">
        {t('Track your daily usage. Your AI service is managed by the workspace.', 'Theo dõi mức sử dụng hằng ngày. Dịch vụ AI được quản lý bởi không gian làm việc.')}
      </p>
    </div>
    {#if onRefresh}
      <button
        type="button"
        onclick={onRefresh}
        disabled={loading}
        class="px-3 py-1.5 text-sm font-medium rounded-lg border border-slate-300 dark:border-slate-700 hover:bg-slate-50 dark:hover:bg-slate-800 disabled:opacity-50"
      >
        {loading ? t("Refreshing…", "Đang làm mới…") : t("Refresh Quota", "Làm mới hạn mức")}
      </button>
    {/if}
  </div>

  {#if error}
    <div class="p-3 rounded-lg bg-red-50 dark:bg-red-950/30 border border-red-200 dark:border-red-900 text-sm text-red-700 dark:text-red-400">
      {error}
    </div>
  {:else if quota}
    {#if !quota.aiServiceEnabled}
      <div class="p-3 rounded-lg bg-amber-50 dark:bg-amber-950/30 border border-amber-200 dark:border-amber-900 text-sm text-amber-800 dark:text-amber-300">
        {t('AI service is temporarily paused by an administrator. Workspace documents, tasks, and notes remain accessible.', 'Quản trị viên đã tạm dừng dịch vụ AI. Bạn vẫn có thể truy cập tài liệu, công việc và ghi chú.')}
      </div>
    {:else if !quota.isAiAccessEnabled}
      <div class="p-3 rounded-lg bg-red-50 dark:bg-red-950/30 border border-red-200 dark:border-red-900 text-sm text-red-700 dark:text-red-400">
        {t('AI access is currently disabled for your account. Contact an administrator to re-enable assistant quotas.', 'Tài khoản của bạn đang bị tắt quyền sử dụng AI. Liên hệ quản trị viên để được cấp lại hạn mức trợ lý.')}
      </div>
    {/if}

    <div class="grid grid-cols-1 md:grid-cols-3 gap-4 text-sm">
      <div class="p-3.5 rounded-lg border border-slate-100 dark:border-slate-800 bg-slate-50/70 dark:bg-slate-800/40 space-y-2">
        <div class="flex justify-between font-medium">
          <span title={quota.usageDateUtc}>{t("Daily requests", "Lượt yêu cầu mỗi ngày")}</span>
          <span class="font-mono">{quota.dailyRequestsUsed} / {quota.dailyRequestsLimit}</span>
        </div>
        <div class="w-full h-2 bg-slate-200 dark:bg-slate-700 rounded-full overflow-hidden">
          <div class="progress-fill" style:--progress={requestPct / 100}></div>
        </div>
      </div>

      <div class="p-3.5 rounded-lg border border-slate-100 dark:border-slate-800 bg-slate-50/70 dark:bg-slate-800/40 space-y-2">
        <div class="flex justify-between font-medium">
          <span>{t("Daily Token Allowance", "Hạn mức token mỗi ngày")}</span>
          <span class="font-mono">{quota.dailyTokensUsed.toLocaleString(dateLocale())} / {quota.dailyTokensLimit.toLocaleString(dateLocale())}</span>
        </div>
        <div class="w-full h-2 bg-slate-200 dark:bg-slate-700 rounded-full overflow-hidden">
          <div class="progress-fill" style:--progress={tokenPct / 100}></div>
        </div>
      </div>

      <div class="p-3.5 rounded-lg border border-slate-100 dark:border-slate-800 bg-slate-50/70 dark:bg-slate-800/40 flex flex-col justify-between">
        <span class="font-medium text-slate-600 dark:text-slate-300">{t("Concurrent Active Jobs", "Tác vụ đang chạy đồng thời")}</span>
        <div class="text-lg font-bold font-mono text-slate-900 dark:text-slate-100">
          {quota.activeJobsCount} <span class="text-sm font-normal text-slate-500">/ {quota.maxActiveJobsPerUser} {t('max', 'tối đa')}</span>
        </div>
      </div>
    </div>
  {:else if loading}
    <p class="text-sm text-slate-500">{t("Loading AI quota metrics…", "Đang tải hạn mức AI…")}</p>
  {/if}
</section>
