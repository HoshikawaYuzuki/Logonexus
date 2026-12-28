<script lang="ts">
  import { t, dateLocale, enumLabel } from '#lib/i18n.svelte.js';
  import { onMount } from 'svelte';
  import { getHealth } from '#lib/api/assistantApi.js';
  import type { HealthStatus } from '#lib/api/types.js';

  let health = $state<HealthStatus | null>(null);
  let loading = $state(true);
  let error = $state<string | null>(null);

  export async function loadHealth() {
    loading = true;
    error = null;
    try {
      health = await getHealth();
    } catch (e) {
      error = e instanceof Error ? e.message : t("Unable to reach backend", "Không thể kết nối máy chủ");
    } finally {
      loading = false;
    }
  }

  onMount(() => {
    void loadHealth();
  });
</script>

<section class="rounded-xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-6 shadow-sm">
  <div class="flex flex-wrap items-center justify-between gap-3 mb-3">
    <h3 class="text-sm font-semibold text-slate-800 dark:text-slate-200">{t("Service status", "Trạng thái dịch vụ")}</h3>
    <button
      type="button"
      onclick={loadHealth}
      disabled={loading}
      class="px-2.5 py-1 text-sm rounded-md border border-slate-300 dark:border-slate-700 hover:bg-slate-50 dark:hover:bg-slate-800 disabled:opacity-50"
    >
      {loading ? t("Checking…", "Đang kiểm tra…") : t("Refresh", "Làm mới")}
    </button>
  </div>

  {#if error}
    <p class="text-sm text-red-600 dark:text-red-400">{error}</p>
  {:else if health}
    <div class="grid grid-cols-2 sm:grid-cols-4 gap-3 text-sm">
      <div class="p-2.5 rounded-lg bg-slate-50 dark:bg-slate-800/60">
        <div class="text-slate-500 uppercase tracking-wide text-[10px]">{t("API Status", "Trạng thái API")}</div>
        <div class="mt-0.5 font-semibold text-emerald-600 dark:text-emerald-400">{enumLabel(health.status)}</div>
      </div>
      <div class="p-2.5 rounded-lg bg-slate-50 dark:bg-slate-800/60">
        <div class="text-slate-500 uppercase tracking-wide text-[10px]">{t("Database", "Cơ sở dữ liệu")}</div>
        <div
          class="mt-0.5 font-semibold {health.database === 'connected'
            ? 'text-emerald-600 dark:text-emerald-400'
            : 'text-amber-600 dark:text-amber-400'}"
        >
          {health.database}
        </div>
      </div>
      <div class="p-2.5 rounded-lg bg-slate-50 dark:bg-slate-800/60">
        <div class="text-slate-500 uppercase tracking-wide text-[10px]">{t("Server AI Service", "Dịch vụ AI máy chủ")}</div>
        <div
          class="mt-0.5 font-semibold {health.aiServiceEnabled
            ? 'text-blue-600 dark:text-blue-400'
            : 'text-red-600 dark:text-red-400'}"
        >
          {health.aiServiceEnabled ? t("Enabled", "Đã bật") : t("Paused", "Tạm dừng")}
        </div>
      </div>
      <div class="p-2.5 rounded-lg bg-slate-50 dark:bg-slate-800/60">
        <div class="text-slate-500 uppercase tracking-wide text-[10px]">{t("Build Version", "Phiên bản")}</div>
        <div class="mt-0.5 font-mono font-semibold text-slate-700 dark:text-slate-300">
          v{health.version}
        </div>
      </div>
    </div>
  {:else if loading}
    <p class="text-sm text-slate-500">{t("Checking backend connectivity…", "Đang kiểm tra kết nối máy chủ…")}</p>
  {/if}
</section>
