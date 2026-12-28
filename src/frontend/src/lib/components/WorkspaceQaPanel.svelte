<script lang="ts">
  import { t, dateLocale } from '#lib/i18n.svelte.js';
  import MessageSquare from '@lucide/svelte/icons/message-square';
  import ArrowUpRight from '@lucide/svelte/icons/arrow-up-right';
  import { workspaceSession } from '#lib/stores/session.svelte.js';
  import { askWorkspaceQa } from '#lib/api/assistantApi.js';
  import { createJob } from '#lib/api/jobsApi.js';
  import type {
    DocumentCollectionSummary,
    ProjectDto,
    QaResponseDto,
  } from '#lib/api/types.js';
  import { getCitationHref, toggleStringSelection } from '#lib/utils/assistantHelpers.js';

  interface Props {
    workspaceId?: string;
    projects: ProjectDto[];
    documents: DocumentCollectionSummary[];
    onQuotaChanged: () => Promise<void>;
  }

  let { workspaceId, projects, documents, onQuotaChanged }: Props = $props();

  let question = $state('');
  let includeNotes = $state(true);
  let selectedProjectId = $state('');
  let selectedDocumentIds = $state<string[]>([]);
  let qaBusy = $state(false);
  let indexBusy = $state(false);
  let qaError = $state<string | null>(null);
  let qaNotice = $state<string | null>(null);
  let qaResult = $state<QaResponseDto | null>(null);

  async function handleAskQuestion(e: SubmitEvent) {
    e.preventDefault();
    const trimmed = question.trim();
    if (!trimmed || !workspaceSession.canWriteActiveWorkspace) return;

    qaBusy = true;
    qaError = null;
    qaNotice = null;
    try {
      qaResult = await askWorkspaceQa({
        workspaceId,
        question: trimmed,
        projectId: selectedProjectId || null,
        documentIds: selectedDocumentIds.length > 0 ? selectedDocumentIds : undefined,
        includeNotes,
      });
      await onQuotaChanged();
    } catch (err) {
      qaError = err instanceof Error ? err.message : t("Failed to answer question.","Không trả lời được câu hỏi.");
    } finally {
      qaBusy = false;
    }
  }

  async function handleIndexWorkspace() {
    if (!workspaceSession.canWriteActiveWorkspace) return;
    indexBusy = true;
    qaError = null;
    qaNotice = null;
    try {
      const created = await createJob({
        jobType: 'IndexEmbeddings',
        workspaceId: workspaceId ?? null,
      });
      qaNotice = t(`Queued embedding indexing job (${created.id.slice(0, 8)}…). Open Documents to inspect progress.`, `Đã xếp hàng tác vụ lập chỉ mục ngữ nghĩa (${created.id.slice(0, 8)}…). Mở Tài liệu để xem tiến độ.`);
      await onQuotaChanged();
    } catch (err) {
      qaError = err instanceof Error ? err.message : t("Failed to start workspace embedding job.","Không khởi động được tiến trình lập chỉ mục.");
    } finally {
      indexBusy = false;
    }
  }
</script>

<section class="rounded-xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-5 space-y-5 text-sm">
  <div class="flex flex-wrap items-center justify-between gap-3 border-b border-slate-100 dark:border-slate-800 pb-3">
    <div>
      <h2 class="text-sm font-bold text-slate-900 dark:text-slate-100">
        <span class="flex items-center gap-2"><MessageSquare size={19} /> {t("Ask your workspace","Hỏi không gian làm việc")}</span>
      </h2>
      <p class="text-slate-500">
        {t("Get answers from your documents and notes, with sources you can open and verify.","Nhận câu trả lời từ tài liệu và ghi chú kèm nguồn để kiểm tra.")}
      </p>
    </div>

    <div class="flex items-center gap-2">
      <button
        type="button"
        onclick={handleIndexWorkspace}
        disabled={indexBusy || !workspaceSession.canWriteActiveWorkspace}
        class="px-3 py-1.5 rounded-lg border border-indigo-300 dark:border-indigo-700 text-indigo-700 dark:text-indigo-300 font-semibold hover:bg-indigo-50 dark:hover:bg-indigo-950/30 disabled:opacity-50"
      >
        {indexBusy ? t("Queueing…","Đang xếp hàng…") : t("Refresh source index","Cập nhật chỉ mục nguồn")}
      </button>
    </div>
  </div>

  <details class="rounded-lg border border-slate-200 p-3"><summary class="cursor-pointer font-medium text-slate-600">{t("Choose sources","Chọn nguồn")} <span class="font-normal text-xs">· {selectedDocumentIds.length ? t(`${selectedDocumentIds.length} documents`, `${selectedDocumentIds.length} tài liệu`) : t("All documents", "Tất cả tài liệu")}{includeNotes ? t(" and notes", " và ghi chú") : ""}</span></summary>
  <div class="grid grid-cols-1 md:grid-cols-2 gap-3 mt-4">
    <label class="space-y-1 block">
      <span class="text-[11px] font-medium text-slate-600 dark:text-slate-400">
        {t("Notes project","Dự án ghi chú")}
      </span>
      <select
        bind:value={selectedProjectId}
        disabled={!includeNotes}
        class="w-full px-2.5 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950 disabled:opacity-50"
      >
        <option value="">{t("All accessible projects","Tất cả dự án có quyền truy cập")}</option>
        {#each projects as proj (proj.id)}
          <option value={proj.id}>{proj.title}</option>
        {/each}
      </select>
    </label>

    <div class="flex items-end pb-1">
      <label class="inline-flex items-center gap-2 cursor-pointer">
        <input type="checkbox" bind:checked={includeNotes} class="rounded border-slate-300" />
        <span class="font-medium text-slate-700 dark:text-slate-200">
          {t("Include workspace notes","Bao gồm ghi chú của không gian")}
        </span>
      </label>
    </div>
  </div>

  {#if documents.length > 0}
    <div class="space-y-1.5">
      <div class="text-[11px] font-medium text-slate-600 dark:text-slate-400">
        {t("Documents (","Tài liệu (")}{selectedDocumentIds.length === 0 ? t('All accessible documents', 'Tất cả tài liệu có quyền truy cập') : t(`${selectedDocumentIds.length} selected`, `${selectedDocumentIds.length} đã chọn`)})
      </div>
      <div class="flex flex-wrap gap-1.5">
        {#each documents as doc (doc.id)}
          {@const selected = selectedDocumentIds.includes(doc.id)}
          <button
            type="button"
            onclick={() => (selectedDocumentIds = toggleStringSelection(selectedDocumentIds, doc.id))}
            class="px-2.5 py-1 rounded-full border text-[11px] font-medium transition-colors {selected
              ? 'bg-indigo-600 text-white border-indigo-600'
              : 'border-slate-300 dark:border-slate-700 text-slate-700 dark:text-slate-300 hover:bg-slate-100 dark:hover:bg-slate-800'}"
          >
            {doc.title}
          </button>
        {/each}
      </div>
    </div>
  {/if}

  </details>

  <form onsubmit={handleAskQuestion} class="space-y-2.5">
    <textarea
      bind:value={question}
      rows={4}
      placeholder={t("What decisions were made in our latest meeting?","Cuộc họp gần nhất đã đưa ra quyết định gì?")}
      aria-label={t("Workspace question","Câu hỏi về không gian")}
      class="w-full px-3 py-2 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950 focus:outline-none focus:ring-2 focus:ring-indigo-500"
    ></textarea>
    <div class="flex justify-end">
      <button
        type="submit"
        disabled={qaBusy || !question.trim() || !workspaceSession.canWriteActiveWorkspace}
        class="btn-primary inline-flex items-center gap-2"
      >
        {qaBusy ? t("Finding sources and preparing answer…","Đang tìm nguồn và chuẩn bị câu trả lời…") : t("Ask a question","Đặt câu hỏi")} <ArrowUpRight size={16} />
      </button>
    </div>
  </form>

  {#if qaError}
    <div class="p-3 rounded-lg bg-red-50 dark:bg-red-950/30 border border-red-200 dark:border-red-900 text-red-700 dark:text-red-400">
      {qaError}
    </div>
  {/if}

  {#if qaNotice}
    <div class="p-3 rounded-lg bg-emerald-50 dark:bg-emerald-950/30 border border-emerald-200 dark:border-emerald-900 text-emerald-700 dark:text-emerald-300 flex items-center justify-between gap-2">
      <span>{qaNotice}</span>
      <a href="/documents" class="font-semibold underline shrink-0">{t("View Jobs →","Xem tiến trình →")}</a>
    </div>
  {/if}

  {#if qaResult}
    <div class="p-4 rounded-xl bg-slate-50 dark:bg-slate-950/70 border border-slate-200 dark:border-slate-800 space-y-3">
      <div class="flex flex-wrap items-center justify-between gap-2">
        <span
          class="px-2 py-0.5 rounded-full text-[11px] font-semibold {qaResult.grounded
            ? 'bg-emerald-100 text-emerald-800 dark:bg-emerald-950/60 dark:text-emerald-300'
            : 'bg-amber-100 text-amber-800 dark:bg-amber-950/60 dark:text-amber-300'}"
        >
          {qaResult.grounded ? t("Answer supported by your sources","Câu trả lời có nguồn hỗ trợ") : t("More evidence needed","Cần thêm bằng chứng")}
        </span>
        <span class="font-mono text-[10px] text-slate-500">
          {qaResult.usage.modelUsed} · {qaResult.usage.totalTokens} {t("tokens", "token")}
        </span>
      </div>

      <p class="text-sm text-slate-800 dark:text-slate-100 whitespace-pre-wrap leading-relaxed">
        {qaResult.answer}
      </p>

      {#if qaResult.citations.length > 0}
        <div class="pt-2 border-t border-slate-200 dark:border-slate-800 space-y-2">
          <div class="font-semibold text-[11px] uppercase tracking-wide text-slate-500">
            {t("Citations (","Trích dẫn (")}{qaResult.citations.length})
          </div>
          {#each qaResult.citations as cit, idx (`${cit.sourceType}:${cit.sourceId}:${idx}`)}
            <div class="p-2.5 rounded-lg bg-white dark:bg-slate-900 border border-slate-200 dark:border-slate-800 space-y-1">
              <div class="flex flex-wrap items-center justify-between gap-2">
                <div class="flex items-center gap-1.5">
                  <span class="px-1.5 py-0.5 rounded bg-indigo-100 dark:bg-indigo-950/60 text-indigo-700 dark:text-indigo-300 text-[10px] font-semibold">
                    [{idx + 1}] {cit.sourceType === 'Note' ? t('Note', 'Ghi chú') : t('Doc Chunk', 'Đoạn tài liệu')}
                  </span>
                  <span class="font-medium text-slate-800 dark:text-slate-200">
                    {cit.title ?? cit.sourceFileName ?? t('Workspace Source', 'Nguồn trong không gian')}
                    {#if cit.chunkOrder !== null && cit.chunkOrder !== undefined}
                      · {t("Chunk", "Đoạn")} #{cit.chunkOrder + 1}
                    {/if}
                  </span>
                </div>
                <a
                  href={getCitationHref(cit)}
                  class="text-blue-600 dark:text-blue-400 font-semibold hover:underline"
                >
                  {t("Open source →","Mở nguồn →")}
                </a>
              </div>
              <blockquote class="pl-2.5 border-l-2 border-indigo-400 text-slate-600 dark:text-slate-300 italic">
                "{cit.quote}"
              </blockquote>
            </div>
          {/each}
        </div>
      {/if}
    </div>
  {/if}
</section>
