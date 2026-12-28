<script lang="ts">
  import { t, dateLocale, enumLabel } from '#lib/i18n.svelte.js';
  import { onMount } from 'svelte';
  import { afterNavigate } from '$app/navigation';
  import { page } from '$app/state';
  import {
    deleteDocument,
    getDocumentDetail,
    getSourceFileDownloadUrl,
    listDocuments
  } from '#lib/api/documentsApi.js';
  import { createJob, getJobs } from '#lib/api/jobsApi.js';
  import Upload from '@lucide/svelte/icons/upload';
  import Search from '@lucide/svelte/icons/search';
  import FileText from '@lucide/svelte/icons/file-text';
  import type {
    DocumentCollectionSummary,
    DocumentDetailResponse,
    ProcessingJobSummary,
    ProcessingJobType,
    UploadResponse
  } from '#lib/api/types.js';
  import { formatByteSize } from '#lib/utils/fileStaging.js';
  import JobHistoryTable from '#lib/components/JobHistoryTable.svelte';
  import JobRunnerPanel from '#lib/components/JobRunnerPanel.svelte';
  import KnowledgePanel from '#lib/components/KnowledgePanel.svelte';
  import MultiFileUploadSection from '#lib/components/MultiFileUploadSection.svelte';
  import { workspaceSession } from '#lib/stores/session.svelte.js';

  let showUpload = $state(false);
  let search = $state('');
  let activeTab = $state('files');
  let documents = $state<DocumentCollectionSummary[]>([]);
  let jobs = $state<ProcessingJobSummary[]>([]);
  let selectedDocId = $state<string | null>(null);
  let filteredDocuments = $derived(
    documents.filter((doc) => doc.title.toLowerCase().includes(search.trim().toLowerCase()))
  );
  let selectedJobs = $derived(jobs.filter((job) => job.documentCollectionId === selectedDocId));
  let selectedDetail = $state<DocumentDetailResponse | null>(null);
  let loadingDetail = $state(false);
  let activeJobId = $state<string | null>(null);
  let knowledgeRefreshKey = $state(0);
  let loadingData = $state(false);
  let actionError = $state<string | null>(null);

  let canWrite = $derived(workspaceSession.canWriteActiveWorkspace);
  let activeWsId = $derived(workspaceSession.activeWorkspaceId ?? undefined);

  let selectedDoc = $derived(documents.find((d) => d.id === selectedDocId) ?? null);
  let hasPendingOcr = $derived(
    selectedDetail?.files.some((f) => f.extractionStatus === 'PendingOcr') ?? false
  );

  async function loadSelectedDetail(docId: string | null) {
    if (!docId) {
      selectedDetail = null;
      return;
    }
    loadingDetail = true;
    try {
      const detail = await getDocumentDetail(docId);
      if (selectedDocId === docId) {
        selectedDetail = detail;
      }
    } catch {
      if (selectedDocId === docId) {
        selectedDetail = null;
      }
    } finally {
      loadingDetail = false;
    }
  }

  async function reloadWorkspaceData() {
    if (!workspaceSession.user) return;
    loadingData = true;
    actionError = null;
    try {
      const targetWsId = workspaceSession.activeWorkspaceId ?? undefined;
      const [docs, jobList] = await Promise.all([listDocuments(targetWsId), getJobs(targetWsId)]);
      documents = docs;
      jobs = jobList;
      if (page.url.searchParams.get('upload') === '1') showUpload = true;
      const requestedDocId = page.url.searchParams.get('docId');
      if (requestedDocId && docs.some((d) => d.id === requestedDocId)) {
        selectedDocId = requestedDocId;
      } else if ((!selectedDocId || !docs.some((d) => d.id === selectedDocId)) && docs.length > 0) {
        selectedDocId = docs[0].id;
      } else if (docs.length === 0) {
        selectedDocId = null;
      }
      if ((!activeJobId || !jobList.some((j) => j.id === activeJobId)) && jobList.length > 0) {
        activeJobId = jobList[0].id;
      } else if (jobList.length === 0) {
        activeJobId = null;
      }
      await Promise.all([workspaceSession.refreshQuota(), loadSelectedDetail(selectedDocId)]);
    } catch (e) {
      actionError = e instanceof Error ? e.message : t("Failed to load workspace documents.","Không tải được tài liệu không gian.");
    } finally {
      loadingData = false;
    }
  }

  async function handleUploaded(res: UploadResponse) {
    selectedDocId = res.documentCollectionId;
    showUpload = false;
    await reloadWorkspaceData();
  }

  async function handleStartJob(docId: string, jobType: ProcessingJobType) {
    actionError = null;
    try {
      const created = await createJob({ documentCollectionId: docId, jobType });
      activeJobId = created.id;
      activeTab = 'jobs';
      await reloadWorkspaceData();
    } catch (e) {
      actionError = e instanceof Error ? e.message : t("Unable to start background job.","Không khởi động được tiến trình nền.");
    }
  }

  async function handleDeleteDoc(docId: string) {
    actionError = null;
    try {
      await deleteDocument(docId);
      if (selectedDocId === docId) selectedDocId = null;
      await reloadWorkspaceData();
    } catch (e) {
      actionError = e instanceof Error ? e.message : t("Unable to delete document.","Không xóa được tài liệu.");
    }
  }

  function handleJobSummaryUpdated(updated: ProcessingJobSummary) {
    const prev = jobs.find((j) => j.id === updated.id);
    jobs = jobs.map((j) => (j.id === updated.id ? { ...j, ...updated } : j));
    if (updated.status === 'Completed' && prev?.status !== 'Completed') {
      if (updated.jobType === 'KnowledgeExtract' && selectedDocId === updated.documentCollectionId) {
        knowledgeRefreshKey += 1;
      }
      if (updated.jobType === 'DocumentOcr' || updated.jobType === 'DocumentIngest') {
        void reloadWorkspaceData();
      } else {
        void workspaceSession.refreshQuota();
      }
    }
  }

  $effect(() => {
    const id = selectedDocId;
    if (workspaceSession.user && id) {
      void loadSelectedDetail(id);
    } else {
      selectedDetail = null;
    }
  });

  $effect(() => {
    const userId = workspaceSession.user?.id;
    const wsId = workspaceSession.activeWorkspaceId;
    if (userId && wsId !== undefined) {
      void reloadWorkspaceData();
    }
  });

  onMount(() => {
    if (workspaceSession.user) {
      void reloadWorkspaceData();
    }
  });

  afterNavigate(() => {
    if (page.url.searchParams.get('upload') === '1') showUpload = true;
    const requestedDocId = page.url.searchParams.get('docId');
    if (
      requestedDocId &&
      documents.some((d) => d.id === requestedDocId) &&
      selectedDocId !== requestedDocId
    ) {
      selectedDocId = requestedDocId;
    }
  });
</script>

<div class="space-y-6">
  <div class="page-heading">
    <div>
      <h1>{t("Documents","Tài liệu")}</h1>
      <p>{t("Search files, check processing and review extracted knowledge.","Tìm tệp, theo dõi xử lý và xem kiến thức đã trích xuất.")}</p>
    </div>
    {#if workspaceSession.user}<div class="flex flex-wrap gap-2">
        <button type="button" class="btn-secondary" onclick={reloadWorkspaceData} disabled={loadingData}
          >{loadingData ? t('Refreshing…', 'Đang làm mới…') : t("Refresh","Cập nhật")}</button
        >
        {#if canWrite}<button
            type="button"
            class="btn-primary"
            aria-expanded={showUpload}
            aria-controls="document-upload"
            onclick={() => (showUpload = !showUpload)}
            ><Upload size={16} /> {showUpload ? t("Close upload","Đóng phần tải lên") : t("Upload documents","Tải tài liệu")}</button
          >{/if}
      </div>{/if}
  </div>
  {#if workspaceSession.user}
    {#if actionError}<div
        role="alert"
        class="rounded-lg border border-red-200 bg-red-50 p-3 text-sm text-red-700"
      >
        {actionError}
      </div>{/if}
    {#if !canWrite}<p class="rounded-lg border border-slate-200 bg-white p-3 text-sm text-slate-600">
        {t("You have view access to","Bạn có quyền xem")} {workspaceSession.activeWorkspace?.name ?? t('this workspace', 'không gian này')}{t(". An editor or owner can upload and process documents.", ". Người chỉnh sửa hoặc chủ sở hữu có thể tải lên và xử lý tài liệu.")}
      </p>{/if}
    {#if canWrite}<div id="document-upload" hidden={!showUpload}>
        <MultiFileUploadSection workspaceId={activeWsId} onUploaded={handleUploaded} />
      </div>{/if}
    <section class="surface overflow-hidden">
      <div class="flex flex-wrap items-center justify-between gap-4 border-b border-slate-200 p-5">
        <div>
          <h2 class="text-base font-semibold">
            {t("Document library","Thư viện tài liệu")} <span class="ml-2 text-sm font-normal text-slate-500"
              >{documents.length}</span
            >
          </h2>
          <p class="mt-1 text-sm text-slate-500">
            {t("Select a document to explore its files and knowledge.","Chọn tài liệu để xem tệp và kiến thức.")}
          </p>
        </div>
        <label class="relative block w-full sm:w-72"
          ><Search size={16} class="absolute left-3 top-3 text-slate-400" /><input
            type="search"
            aria-label={t("Search documents","Tìm tài liệu")}
            bind:value={search}
            placeholder={t("Search documents…","Tìm tài liệu…")}
            class="w-full rounded-lg border border-slate-200 py-2 pl-9 pr-3 text-sm"
          /></label
        >
      </div>
      {#if loadingData && documents.length === 0}<div class="empty-state">{t("Loading documents…","Đang tải tài liệu…")}</div>
      {:else if documents.length === 0}<div class="empty-state">
          <FileText size={32} />
          <h3 class="font-semibold">{t("Build your document library","Xây dựng thư viện tài liệu")}</h3>
          <p>{t("Upload files to bring your team's knowledge together.","Tải tệp để tập hợp kiến thức của nhóm.")}</p>
          {#if canWrite}<button type="button" class="btn-primary" onclick={() => (showUpload = true)}
              >{t("Upload your first document","Tải tài liệu đầu tiên")}</button
            >{/if}
        </div>
      {:else if filteredDocuments.length === 0}<div class="empty-state">
          <p>{t("No documents match “","Không có tài liệu khớp với “")}{search}”.</p>
          <button type="button" class="btn-secondary" onclick={() => (search = '')}>{t("Clear search","Xóa tìm kiếm")}</button>
        </div>
      {:else}<div class="divide-y divide-slate-100 max-h-80 overflow-y-auto">
          {#each filteredDocuments as doc (doc.id)}
            <button
              type="button"
              onclick={() => {
                selectedDocId = doc.id;
                activeTab = 'files';
              }}
              aria-pressed={selectedDocId === doc.id}
              class="flex w-full items-center gap-4 p-4 text-left transition-colors hover:bg-slate-50 {selectedDocId ===
              doc.id
                ? 'bg-blue-50/60'
                : ''}"
            >
              <span class="rounded-lg bg-slate-100 p-3 text-slate-500"><FileText size={20} /></span><span
                class="min-w-0 flex-1"
                ><span class="block truncate text-sm font-semibold text-slate-900">{doc.title}</span
                ><span class="mt-1 block text-xs text-slate-500"
                  >{doc.sourceCount}
                  {doc.sourceCount === 1 ? 'file' : 'files'} · {doc.chunkCount}
                  {doc.chunkCount === 1 ? 'section' : 'sections'}</span
                ></span
              ><span class="rounded-full bg-slate-100 px-2.5 py-1 text-xs text-slate-600"
                >{doc.processingStatus}</span
              >
            </button>
          {/each}
        </div>{/if}
    </section>
    {#if selectedDoc}
      <section class="surface">
        <div class="flex flex-wrap items-start justify-between gap-3 p-5">
          <div class="min-w-0">
            <p class="mb-1 text-xs font-medium uppercase tracking-wider text-slate-500">
              {t("Selected document","Tài liệu đã chọn")}
            </p>
            <h2 class="break-words text-lg font-semibold">{selectedDoc.title}</h2>
          </div>
          {#if canWrite}<details class="relative">
              <summary class="btn-secondary cursor-pointer">{t("Document actions","Thao tác tài liệu")}</summary>
              <div
                class="fluent-acrylic absolute right-0 z-10 mt-2 grid min-w-56 gap-2 rounded-xl border p-3"
              >
                {#if selectedDoc.processingStatus === 'Processing'}<button
                    type="button"
                    class="btn-secondary"
                    onclick={() => selectedDoc && handleStartJob(selectedDoc.id, 'DocumentOcr')}
                    >{t("Run OCR","Nhận dạng chữ OCR")}</button
                  >{/if}
                <button
                  type="button"
                  class="btn-secondary"
                  disabled={selectedDoc.chunkCount === 0}
                  onclick={() => selectedDoc && handleStartJob(selectedDoc.id, 'KnowledgeExtract')}
                  >{t("Extract knowledge","Trích xuất kiến thức")}</button
                >
                <button
                  type="button"
                  class="btn-secondary"
                  disabled={selectedDoc.chunkCount === 0}
                  onclick={() => selectedDoc && handleStartJob(selectedDoc.id, 'IndexEmbeddings')}
                  >{t("Index for search","Lập chỉ mục tìm kiếm")}</button
                >
                <button
                  type="button"
                  class="rounded-lg px-3 py-2 text-sm text-red-600 hover:bg-red-50"
                  onclick={() => selectedDoc && handleDeleteDoc(selectedDoc.id)}>{t("Delete document","Xóa tài liệu")}</button
                >
              </div>
            </details>{/if}
        </div>
        <nav aria-label={t("Document sections","Mục tài liệu")} class="flex gap-1 border-b border-slate-200 px-3 sm:px-5">
          {#each [{ id: 'files', label: t("Source files","Tệp nguồn") }, { id: 'knowledge', label: t("Knowledge","Kiến thức") }, { id: 'jobs', label: t("Processing jobs","Tiến trình xử lý") }] as tab (tab.id)}
            <button
              type="button"
              aria-current={activeTab === tab.id ? 'page' : undefined}
              class="border-b-2 px-2 py-3 text-sm font-medium {activeTab === tab.id
                ? 'border-blue-600 text-blue-700'
                : 'border-transparent text-slate-500 hover:text-slate-900'}"
              onclick={() => (activeTab = tab.id)}>{tab.label}</button
            >
          {/each}
        </nav>
        <div hidden={activeTab !== 'files'} class="p-4">
          {#if selectedDocId && (loadingDetail || selectedDetail)}
            <section
              class="rounded-xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-5 shadow-sm space-y-3"
            >
              <div
                class="flex flex-wrap items-center justify-between gap-2 border-b border-slate-100 dark:border-slate-800 pb-2.5"
              >
                <div>
                  <h3 class="text-base font-semibold">
                    {t("Source Files —","Tệp nguồn —")} {selectedDetail?.title ?? selectedDoc?.title ?? ''}
                  </h3>
                  <p class="text-xs text-slate-500">
                    {t("Download original uploaded binaries or trigger OCR for scanned images/PDFs.","Tải tệp gốc hoặc nhận dạng chữ từ ảnh và PDF quét.")}
                  </p>
                </div>
                {#if canWrite && hasPendingOcr && selectedDetail}
                  <button
                    type="button"
                    onclick={() => selectedDetail && handleStartJob(selectedDetail.id, 'DocumentOcr')}
                    class="px-3 py-1.5 text-xs font-semibold rounded-lg bg-amber-600 hover:bg-amber-700 text-white"
                  >
                    {t("Run Document OCR","Nhận dạng chữ tài liệu")}
                  </button>
                {/if}
              </div>

              {#if loadingDetail && !selectedDetail}
                <p class="text-xs text-slate-500">{t("Loading source files…","Đang tải tệp nguồn…")}</p>
              {:else if selectedDetail}
                <div
                  class="divide-y divide-slate-100 dark:divide-slate-800 rounded-lg border border-slate-200 dark:border-slate-800 text-xs"
                >
                  {#each selectedDetail.files as file (file.id)}
                    <div class="p-3 flex flex-wrap items-center justify-between gap-2">
                      <div class="space-y-0.5">
                        <div class="font-medium text-slate-900 dark:text-slate-100">
                          #{file.sortOrder + 1} · {file.displayName}
                        </div>
                        <div class="text-[11px] text-slate-500">
                          {t("Format:","Định dạng")} {file.format} · {t("Size:", "Kích thước:")} {formatByteSize(file.byteLength)} · {file.charLength.toLocaleString(dateLocale())}
                          {t("chars · Status:", "ký tự · Trạng thái:")} <span class="font-semibold">{enumLabel(file.extractionStatus)}</span>
                        </div>
                      </div>
                      <a
                        href={getSourceFileDownloadUrl(selectedDetail.id, file.id)}
                        download={file.displayName}
                        class="px-2.5 py-1 rounded border border-slate-300 dark:border-slate-700 hover:bg-slate-50 dark:hover:bg-slate-800 font-medium"
                      >
                        {t("Download","Tải xuống")}
                      </a>
                    </div>
                  {/each}
                </div>
              {/if}
            </section>
          {/if}
        </div>
        <div hidden={activeTab !== 'knowledge'} class="p-4">
          <KnowledgePanel
            documentCollectionId={selectedDocId}
            documentTitle={selectedDoc?.title}
            refreshKey={knowledgeRefreshKey}
            onExtracted={() => workspaceSession.refreshQuota()}
          />
        </div>
        <div hidden={activeTab !== 'jobs'} class="p-4">
          <JobHistoryTable jobs={selectedJobs} {activeJobId} onSelectJob={(id) => (activeJobId = id)} />
        </div>
      </section>
    {/if}
    <div hidden={activeTab !== 'jobs' || !selectedJobs.some((job) => job.id === activeJobId)}>
      <JobRunnerPanel
        {activeJobId}
        {jobs}
        onJobSummaryUpdated={handleJobSummaryUpdated}
        onReloadJobs={reloadWorkspaceData}
      />
    </div>
  {/if}
</div>
