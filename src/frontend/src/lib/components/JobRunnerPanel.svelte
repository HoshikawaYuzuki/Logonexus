<script lang="ts">
  import { validationMessage } from '#lib/utils/validationMessage.js';
  import { t, dateLocale, enumLabel } from '#lib/i18n.svelte.js';
  import { untrack } from 'svelte';
  import { ApiHttpError } from '#lib/api/http.js';
  import {
    cancelJob,
    getJob,
    getJobStatus,
    retryJob,
    updateJobBudget
  } from '#lib/api/jobsApi.js';
  import { getDocumentDetail, renameDocumentFile } from '#lib/api/documentsApi.js';
  import type {
    DocumentDetailResponse,
    ProcessingJobDetail,
    ProcessingJobSummary
  } from '#lib/api/types.js';
  import {
    applyStatusToJobDetail,
    isTerminalJobStatus,
    isValidPositiveQuotaInput,
    mergeStatusIntoJobSummary,
    shouldFetchFullJobDetail
  } from '#lib/utils/jobPolling.js';
  import {
    computeBudgetPrefill,
    isActiveJobResponseCurrent,
    shouldContinueJobPolling,
    validateBudgetIncreaseChecks
  } from '#lib/utils/jobRunnerState.js';

  interface Props {
    activeJobId: string | null;
    jobs: ProcessingJobSummary[];
    onJobSummaryUpdated: (updated: ProcessingJobSummary) => void;
    onReloadJobs: () => Promise<void>;
  }

  let { activeJobId, jobs, onJobSummaryUpdated, onReloadJobs }: Props = $props();

  let activeJobDetail = $state<ProcessingJobDetail | null>(null);
  let progressRatio = $derived(activeJobDetail ? activeJobDetail.completedItems / Math.max(1, activeJobDetail.totalItems) : 0);
  let activeDocDetail = $state<DocumentDetailResponse | null>(null);
  let docDetailLoading = $state(false);
  let editingFileId = $state<string | null>(null);
  let editFileName = $state('');

  let budgetTokensInput = $state<string | number | null>('');
  let budgetRequestsInput = $state<string | number | null>('');
  let budgetRetryLoading = $state(false);
  let budgetSavedNotice = $state<string | null>(null);
  let budgetRetryError = $state<string | null>(null);
  let budgetRetryNeedsRefresh = $state(false);
  let actionError = $state<string | null>(null);

  let pollingInterval: ReturnType<typeof setInterval> | null = null;
  let lastStatusEtag: string | null = null;
  let lastBudgetPrefillKey: string | null = null;
  let selectionGeneration = 0;
  let lastSeenJobId: string | null = null;
  let inFlightRefreshJobId: string | null = null;
  let queuedRefresh: { id: string; forceFull: boolean; generation: number } | null = null;

  function stopPolling() {
    if (pollingInterval !== null) {
      clearInterval(pollingInterval);
      pollingInterval = null;
    }
  }

  function startPolling(generationSnapshot: number) {
    stopPolling();
    if (!activeJobId) return;
    pollingInterval = setInterval(() => {
      if (generationSnapshot !== selectionGeneration || !activeJobId) {
        stopPolling();
        return;
      }
      if (shouldContinueJobPolling(activeJobId, activeJobDetail)) {
        void triggerRefresh(activeJobId, false, generationSnapshot);
      } else {
        stopPolling();
      }
    }, 2000);
  }

  async function loadDocDetail(docId: string, targetJobId: string, gen: number) {
    docDetailLoading = true;
    try {
      const detail = await getDocumentDetail(docId);
      if (
        isActiveJobResponseCurrent(activeJobId, targetJobId, selectionGeneration, gen) &&
        activeJobDetail?.documentCollectionId === docId
      ) {
        activeDocDetail = detail;
      }
    } catch {
      // Non-fatal
    } finally {
      if (gen === selectionGeneration) {
        docDetailLoading = false;
      }
    }
  }

  async function triggerRefresh(
    targetId: string,
    forceFull = false,
    generationSnapshot = selectionGeneration
  ) {
    if (generationSnapshot !== selectionGeneration || activeJobId !== targetId) return;

    if (inFlightRefreshJobId !== null) {
      queuedRefresh = {
        id: targetId,
        forceFull: Boolean(queuedRefresh?.id === targetId && queuedRefresh.forceFull) || forceFull,
        generation: generationSnapshot
      };
      return;
    }

    inFlightRefreshJobId = targetId;
    try {
      const shouldLoadFull = forceFull || !activeJobDetail || activeJobDetail.id !== targetId;
      if (shouldLoadFull) {
        const [detail, statusRes] = await Promise.all([
          getJob(targetId),
          getJobStatus(targetId, null).catch(() => null)
        ]);
        if (!isActiveJobResponseCurrent(activeJobId, targetId, selectionGeneration, generationSnapshot)) return;

        const nextDetail = statusRes?.status ? applyStatusToJobDetail(detail, detail, statusRes.status) : detail;
        activeJobDetail = nextDetail;
        lastStatusEtag = statusRes?.etag ?? null;
        if (!nextDetail.documentCollectionId) {
          activeDocDetail = null;
        } else if (!activeDocDetail || activeDocDetail.id !== nextDetail.documentCollectionId) {
          void loadDocDetail(nextDetail.documentCollectionId, targetId, generationSnapshot);
        }
        onJobSummaryUpdated({ ...nextDetail });
        if (isTerminalJobStatus(nextDetail.status)) stopPolling();
        return;
      }

      const pollRes = await getJobStatus(targetId, lastStatusEtag);
      if (!isActiveJobResponseCurrent(activeJobId, targetId, selectionGeneration, generationSnapshot)) return;

      lastStatusEtag = pollRes.etag ?? lastStatusEtag;
      if (pollRes.notModified || !pollRes.status || !activeJobDetail) return;

      const needsFull = shouldFetchFullJobDetail(activeJobDetail, pollRes.status);
      const summaryEntry = jobs.find((j) => j.id === targetId);
      const merged = applyStatusToJobDetail(activeJobDetail, summaryEntry, pollRes.status);
      activeJobDetail = merged;
      if (summaryEntry) onJobSummaryUpdated(mergeStatusIntoJobSummary(summaryEntry, pollRes.status));

      if (needsFull) {
        const detail = await getJob(targetId);
        if (!isActiveJobResponseCurrent(activeJobId, targetId, selectionGeneration, generationSnapshot)) return;
        activeJobDetail = detail;
        onJobSummaryUpdated({ ...detail });
      }
      if (activeJobDetail && isTerminalJobStatus(activeJobDetail.status)) stopPolling();
    } catch (e) {
      if (isActiveJobResponseCurrent(activeJobId, targetId, selectionGeneration, generationSnapshot)) {
        actionError = e instanceof Error ? e.message : t("Failed to refresh job.","Không cập nhật được tiến trình.");
      }
    } finally {
      inFlightRefreshJobId = null;
      const next = queuedRefresh;
      queuedRefresh = null;
      if (next && isActiveJobResponseCurrent(activeJobId, next.id, selectionGeneration, next.generation)) {
        void triggerRefresh(next.id, next.forceFull, next.generation);
      }
    }
  }

  async function handleRetryOnly(id: string) {
    budgetRetryLoading = true;
    budgetRetryError = null;
    budgetSavedNotice = null;
    budgetRetryNeedsRefresh = false;
    const gen = selectionGeneration;
    try {
      await retryJob(id);
      if (gen !== selectionGeneration) return;
      lastStatusEtag = null;
      startPolling(gen);
      await triggerRefresh(id, true, gen);
      await onReloadJobs();
    } catch (e) {
      if (gen !== selectionGeneration) return;
      if (e instanceof ApiHttpError && e.status === 409) budgetRetryNeedsRefresh = true;
      budgetRetryError = e instanceof Error ? e.message : t("Failed to retry job.","Không thử lại được tiến trình.");
    } finally {
      budgetRetryLoading = false;
    }
  }

  async function handleIncreaseBudgetAndRetry(job: ProcessingJobDetail) {
    const check = validateBudgetIncreaseChecks(
      isValidPositiveQuotaInput(budgetTokensInput),
      isValidPositiveQuotaInput(budgetRequestsInput),
      job
    );
    if (!check.valid) {
      budgetRetryError = validationMessage(check.error);
      return;
    }

    budgetRetryLoading = true;
    budgetRetryError = null;
    budgetSavedNotice = null;
    budgetRetryNeedsRefresh = false;
    const gen = selectionGeneration;

    try {
      const updated = await updateJobBudget(job.id, {
        maxTotalTokens: check.maxTotalTokens,
        maxRequests: check.maxRequests,
        expectedBudgetRevision: job.budgetRevision ?? 0
      });
      if (gen !== selectionGeneration) return;
      lastStatusEtag = null;
      if (activeJobDetail?.id === job.id) activeJobDetail = { ...activeJobDetail, ...updated };
      onJobSummaryUpdated(updated);
      budgetSavedNotice = t(`Updated budget (Rev #${updated.budgetRevision ?? 0}).`, `Đã cập nhật ngân sách (Lần sửa #${updated.budgetRevision ?? 0}).`);

      await retryJob(job.id);
      if (gen !== selectionGeneration) return;
      startPolling(gen);
      await triggerRefresh(job.id, true, gen);
      await onReloadJobs();
    } catch (e) {
      if (gen === selectionGeneration) {
        if (e instanceof ApiHttpError && e.status === 409) budgetRetryNeedsRefresh = true;
        budgetRetryError = e instanceof Error ? e.message : t('Budget/retry update failed.', 'Không cập nhật được ngân sách hoặc lượt thử lại.');
      }
    } finally {
      budgetRetryLoading = false;
    }
  }

  async function handleCancelJob(id: string) {
    actionError = null;
    const gen = selectionGeneration;
    try {
      await cancelJob(id);
      if (gen !== selectionGeneration) return;
      stopPolling();
      await triggerRefresh(id, true, gen);
      await onReloadJobs();
    } catch (e) {
      if (gen === selectionGeneration) {
        actionError = e instanceof Error ? e.message : t("Failed to cancel job.","Không hủy được tiến trình.");
      }
    }
  }

  async function saveFileRename(docId: string, fileId: string) {
    if (!editFileName.trim()) return;
    try {
      const updated = await renameDocumentFile(docId, fileId, editFileName.trim());
      if (activeDocDetail && activeDocDetail.id === docId) {
        activeDocDetail = {
          ...activeDocDetail,
          files: activeDocDetail.files.map((f) => (f.id === fileId ? updated : f))
        };
      }
      editingFileId = null;
    } catch (e) {
      actionError = e instanceof Error ? e.message : t("Failed to rename source file.","Không đổi tên được tệp nguồn.");
    }
  }

  $effect(() => {
    const nextId = activeJobId;
    if (nextId === lastSeenJobId) return;
    lastSeenJobId = nextId;
    selectionGeneration += 1;
    const gen = selectionGeneration;
    stopPolling();
    queuedRefresh = null;
    lastStatusEtag = null;
    budgetSavedNotice = null;
    budgetRetryError = null;
    budgetRetryNeedsRefresh = false;
    actionError = null;

    if (!nextId) {
      activeJobDetail = null;
      activeDocDetail = null;
      return;
    }

    const existingSummary = untrack(() => jobs.find((j) => j.id === nextId));
    activeJobDetail = existingSummary ? { ...existingSummary } : null;
    if (existingSummary?.documentCollectionId) {
      void loadDocDetail(existingSummary.documentCollectionId, nextId, gen);
    } else {
      activeDocDetail = null;
    }
    startPolling(gen);
    void triggerRefresh(nextId, true, gen);
  });

  $effect(() => {
    if (!activeJobDetail || activeJobDetail.status !== 'Failed') {
      lastBudgetPrefillKey = null;
      return;
    }
    const suggestion = computeBudgetPrefill(activeJobDetail);
    if (suggestion.key !== lastBudgetPrefillKey) {
      lastBudgetPrefillKey = suggestion.key;
      budgetTokensInput = suggestion.tokensInput;
      budgetRequestsInput = suggestion.requestsInput;
    }
  });

  $effect(() => () => {
    selectionGeneration += 1;
    stopPolling();
  });
</script>

{#if activeJobDetail}
  <section class="rounded-xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-6 space-y-5">
    <div class="flex flex-wrap items-center justify-between gap-4 border-b border-slate-100 dark:border-slate-800 pb-4">
      <div>
        <div class="flex items-center gap-2">
          <h2 class="text-lg font-semibold">{t("Job details:","Chi tiết tiến trình")} {activeJobDetail.jobType}</h2>
          <span class="px-2.5 py-0.5 rounded-full text-xs font-medium bg-slate-100 dark:bg-slate-800">
            {enumLabel(activeJobDetail.status)}
          </span>
        </div>
        <div class="break-all text-xs text-slate-500 font-mono mt-1">
          {t("ID:","Mã")} {activeJobDetail.id} · {t('Model', 'Mô hình')}: {activeJobDetail.actualModel ?? t('Server-managed', 'Do máy chủ quản lý')}
        </div>
      </div>

      <div class="flex items-center gap-2">
        <button
          type="button"
          onclick={() => activeJobId && triggerRefresh(activeJobId, true, selectionGeneration)}
          class="px-3 py-1.5 text-xs font-medium rounded-lg border border-slate-300 dark:border-slate-700 hover:bg-slate-50 dark:hover:bg-slate-800"
        >
          {t("Refresh","Cập nhật")}
        </button>
        {#if activeJobDetail.status === 'Queued' || activeJobDetail.status === 'Processing'}
          <button
            type="button"
            onclick={() => handleCancelJob(activeJobDetail!.id)}
            class="px-3 py-1.5 text-xs font-medium rounded-lg bg-red-50 text-red-600 hover:bg-red-100 dark:bg-red-950/40 dark:text-red-400"
          >
            {t("Cancel","Hủy")}
          </button>
        {/if}
      </div>
    </div>

    {#if actionError}
      <div class="p-3 bg-red-50 dark:bg-red-950/30 border border-red-200 dark:border-red-900 rounded-lg text-xs text-red-700 dark:text-red-400">
        {actionError}
      </div>
    {/if}

    {#if activeJobDetail.errorMessage}
      <div class="p-3 bg-red-50 dark:bg-red-950/30 border border-red-200 dark:border-red-900 rounded-lg text-xs text-red-700 dark:text-red-400">
        {#if activeJobDetail.errorCode}<span class="font-mono mr-1.5">[{activeJobDetail.errorCode}]</span>{/if}{activeJobDetail.errorMessage}
      </div>
    {/if}

    {#if activeJobDetail.status === 'Failed'}
      <div class="p-4 bg-slate-50 dark:bg-slate-800/40 border border-slate-200 dark:border-slate-700 rounded-xl text-xs space-y-3">
        <div class="flex items-center justify-between">
          <span class="font-semibold">{t("Increase Job Budget & Retry","Tăng hạn mức tiến trình và thử lại")}</span>
          <span class="font-mono text-slate-500">{t("Rev #","Bản #")}{activeJobDetail.budgetRevision ?? 0}</span>
        </div>
        <div class="grid grid-cols-1 sm:grid-cols-2 gap-3">
          <div>
            <label for="jobMaxTokens" class="block text-slate-600 dark:text-slate-400 mb-1">{t("New Max Tokens","Số token tối đa mới")}</label>
            <input id="jobMaxTokens" type="number" bind:value={budgetTokensInput} disabled={budgetRetryLoading} class="w-full px-3 py-1.5 border border-slate-300 dark:border-slate-700 rounded-lg bg-white dark:bg-slate-900 font-mono" />
          </div>
          <div>
            <label for="jobMaxRequests" class="block text-slate-600 dark:text-slate-400 mb-1">{t("New Max Requests","Số yêu cầu tối đa mới")}</label>
            <input id="jobMaxRequests" type="number" bind:value={budgetRequestsInput} disabled={budgetRetryLoading} class="w-full px-3 py-1.5 border border-slate-300 dark:border-slate-700 rounded-lg bg-white dark:bg-slate-900 font-mono" />
          </div>
        </div>
        <div class="flex flex-wrap gap-2">
          <button
            type="button"
            disabled={budgetRetryLoading}
            onclick={() => handleIncreaseBudgetAndRetry(activeJobDetail!)}
            class="px-3.5 py-1.5 bg-blue-600 hover:bg-blue-700 text-white font-semibold rounded-lg disabled:opacity-50"
          >
            {t("Update Budget & Retry","Cập nhật hạn mức và thử lại")}
          </button>
          <button
            type="button"
            disabled={budgetRetryLoading}
            onclick={() => handleRetryOnly(activeJobDetail!.id)}
            class="px-3.5 py-1.5 border border-slate-300 dark:border-slate-700 rounded-lg hover:bg-slate-100 dark:hover:bg-slate-800 disabled:opacity-50"
          >
            {t("Retry Only","Thử lại")}
          </button>
          {#if budgetRetryNeedsRefresh}
            <button
              type="button"
              onclick={() => activeJobId && triggerRefresh(activeJobId, true, selectionGeneration)}
              class="px-3 py-1.5 bg-amber-100 text-amber-900 rounded-lg font-medium"
            >
              {t("Refresh State","Cập nhật trạng thái")}
            </button>
          {/if}
        </div>
        {#if budgetSavedNotice}<p class="text-emerald-600">{budgetSavedNotice}</p>{/if}
        {#if budgetRetryError}<p class="text-red-600">{budgetRetryError}</p>{/if}
      </div>
    {/if}

    <div>
      <div class="flex justify-between text-xs font-medium mb-1.5">
        <span>{t("Progress:","Tiến độ")} {activeJobDetail.completedItems} / {activeJobDetail.totalItems} {t('chunks', 'đoạn')}</span>
        <span>{Math.round(progressRatio * 100)}%</span>
      </div>
      <div class="w-full h-2.5 bg-slate-200 dark:bg-slate-800 rounded-full overflow-hidden">
        <div
          class="progress-fill"
          style:--progress={progressRatio}
        ></div>
      </div>
      <div class="mt-2 text-xs text-slate-500 flex flex-wrap gap-4 font-mono">
        <span>{t("Tokens:","Token")} {(activeJobDetail.totalTokens ?? 0).toLocaleString(dateLocale())} / {(activeJobDetail.maxTotalTokens ?? 100000).toLocaleString(dateLocale())}</span>
        <span>{t("Requests:","Yêu cầu")} {activeJobDetail.requestCount ?? 0} / {activeJobDetail.maxRequests ?? 200}</span>
        <span>{t("Retries:","Số lần thử lại")} {activeJobDetail.transientRetryCount ?? 0}</span>
      </div>
    </div>

    {#if docDetailLoading}
      <p class="text-xs text-slate-500">{t("Loading document files & chunks…","Đang tải tệp và đoạn văn bản…")}</p>
    {:else if activeDocDetail}
      <div class="space-y-3 pt-2 border-t border-slate-100 dark:border-slate-800">
        <h3 class="text-sm font-semibold">{t("Source Files (","Tệp nguồn (")}{activeDocDetail.files.length})</h3>
        <div class="space-y-1.5 text-xs">
          {#each activeDocDetail.files as f (f.id)}
            <div class="flex items-center justify-between gap-2 p-2 rounded-lg bg-slate-50 dark:bg-slate-800/50">
              {#if editingFileId === f.id}
                <div class="flex items-center gap-2 flex-1">
                  <input type="text" bind:value={editFileName} class="flex-1 px-2 py-1 rounded border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-900" />
                  <button type="button" onclick={() => saveFileRename(activeDocDetail!.id, f.id)} class="px-2 py-1 bg-blue-600 text-white rounded">{t("Save","Lưu")}</button>
                  <button type="button" onclick={() => (editingFileId = null)} class="px-2 py-1 border rounded">{t("Cancel","Hủy")}</button>
                </div>
              {:else}
                <div>
                  <span class="font-medium">{f.displayName}</span>
                  <span class="ml-2 font-mono text-[11px] text-slate-500">{f.format} · {f.charLength} {t("chars", "ký tự")}</span>
                </div>
                <button
                  type="button"
                  onclick={() => {
                    editingFileId = f.id;
                    editFileName = f.displayName;
                  }}
                  class="px-2 py-0.5 rounded border border-slate-300 dark:border-slate-700 hover:bg-white dark:hover:bg-slate-900"
                >
                  {t("Rename","Đổi tên")}
                </button>
              {/if}
            </div>
          {/each}
        </div>
      </div>
    {/if}
  </section>
{/if}
