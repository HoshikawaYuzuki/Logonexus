<script lang="ts">
  import { validationMessage } from '#lib/utils/validationMessage.js';
  import { t, dateLocale } from '#lib/i18n.svelte.js';
  import { uploadDocument, uploadDocumentBatch } from '#lib/api/documentsApi.js';
  import type { UploadResponse } from '#lib/api/types.js';
  import {
    MAX_FILES_PER_UPLOAD,
    MAX_MULTI_TOTAL_BYTES,
    MAX_SINGLE_FILE_BYTES,
    SUPPORTED_UPLOAD_ACCEPT,
    buildBatchRenamePreview,
    formatByteSize,
    moveStagedItem,
    removeStagedItemByUid,
    restoreStagedOriginalOrder,
    sortStagedByNaturalOrder,
    validateDisplayNameClient,
    validateStagedFilesBudget,
    type StagedUploadItem
  } from '#lib/utils/fileStaging.js';

  interface Props {
    workspaceId?: string | null;
    disabled?: boolean;
    onUploaded: (result: UploadResponse) => Promise<void> | void;
  }

  let { workspaceId = null, disabled = false, onUploaded }: Props = $props();

  let stagedFiles = $state<StagedUploadItem[]>([]);
  let nextOriginalOrder = $state(0);
  let dragOverDropZone = $state(false);
  let draggedIndex = $state<number | null>(null);

  let documentTitle = $state('');
  let languageHint = $state('');
  let orderConfirmed = $state(false);
  let uploadLoading = $state(false);
  let uploadError = $state<string | null>(null);
  let uploadSuccess = $state<UploadResponse | null>(null);

  let showBatchRename = $state(false);
  let batchPrefix = $state('Section_');
  let batchStartNumber = $state(1);
  let showBatchPreview = $state(false);

  let budget = $derived(validateStagedFilesBudget(stagedFiles));
  let batchPreview = $derived(
    buildBatchRenamePreview(stagedFiles, batchPrefix, batchStartNumber)
  );
  let canSubmit = $derived(
    !disabled &&
      !uploadLoading &&
      stagedFiles.length > 0 &&
      budget.valid &&
      documentTitle.trim().length > 0 &&
      (stagedFiles.length === 1 || orderConfirmed)
  );

  function addIncomingFiles(fileList: FileList | File[]) {
    const incoming = Array.from(fileList);
    if (incoming.length === 0) return;

    uploadError = null;
    uploadSuccess = null;

    const appended: StagedUploadItem[] = [];
    let currentOrig = nextOriginalOrder;

    for (const file of incoming) {
      const uid = `${Date.now()}-${currentOrig}-${Math.random().toString(36).slice(2, 8)}`;
      const baseName = file.name.trim() || `document-${currentOrig + 1}.txt`;
      appended.push({
        uid,
        file,
        originalFileName: baseName,
        displayName: baseName,
        originalOrder: currentOrig,
        sortOrder: stagedFiles.length + appended.length
      });
      currentOrig++;
    }

    stagedFiles = [...stagedFiles, ...appended];
    nextOriginalOrder = currentOrig;
    orderConfirmed = stagedFiles.length === 1;

    if (!documentTitle.trim() && appended.length > 0) {
      documentTitle = appended[0].originalFileName.replace(/\.(txt|md|pdf|docx|xlsx|png|jpe?g|webp)$/i, '');
    }
  }

  function handleFileInputChange(event: Event) {
    const input = event.target as HTMLInputElement;
    if (input.files && input.files.length > 0) {
      addIncomingFiles(input.files);
      input.value = '';
    }
  }

  function handleDropZoneDrop(event: DragEvent) {
    event.preventDefault();
    dragOverDropZone = false;
    if (uploadLoading) return;
    if (event.dataTransfer?.files && event.dataTransfer.files.length > 0) {
      addIncomingFiles(event.dataTransfer.files);
    }
  }

  function removeStagedFile(uid: string) {
    const next = removeStagedItemByUid(stagedFiles, uid);
    stagedFiles = next;
    nextOriginalOrder = next.length;
    orderConfirmed = next.length === 1;
  }

  function clearStagedFiles() {
    stagedFiles = [];
    nextOriginalOrder = 0;
    orderConfirmed = false;
    uploadError = null;
    showBatchPreview = false;
  }

  function applyBatchRename() {
    if (batchPreview.error || batchPreview.items.length !== stagedFiles.length) {
      uploadError = batchPreview.error ?? t("Unable to build batch rename preview.","Không tạo được bản xem trước đổi tên hàng loạt.");
      return;
    }
    const nameMap = new Map(batchPreview.items.map((p) => [p.uid, p.proposedDisplayName]));
    stagedFiles = stagedFiles.map((item) => ({
      ...item,
      displayName: nameMap.get(item.uid) ?? item.displayName
    }));
    showBatchPreview = false;
    uploadError = null;
  }

  async function handleSubmit(event: SubmitEvent) {
    event.preventDefault();
    uploadError = null;
    uploadSuccess = null;

    if (stagedFiles.length === 0) {
      uploadError = t('Please select at least one supported file (.txt, .md, .pdf, .docx, .xlsx, .png, .jpg, .webp).', 'Chọn ít nhất một tệp được hỗ trợ (.txt, .md, .pdf, .docx, .xlsx, .png, .jpg, .webp).');
      return;
    }

    if (!documentTitle.trim()) {
      uploadError = t("Please enter a document collection title.","Hãy nhập tên bộ tài liệu.");
      return;
    }

    if (!budget.valid) {
      uploadError = budget.errors[0] ?? t("Upload validation failed.","Kiểm tra tải lên thất bại.");
      return;
    }

    if (stagedFiles.length > 1 && !orderConfirmed) {
      uploadError = t("Please confirm the document reading order before uploading.","Hãy xác nhận thứ tự đọc tài liệu trước khi tải lên.");
      return;
    }

    for (const item of stagedFiles) {
      const check = validateDisplayNameClient(item.displayName);
      if (!check.valid) {
        uploadError = `"${item.originalFileName}": ${validationMessage(check.error)}`;
        return;
      }
    }

    uploadLoading = true;
    try {
      let result: UploadResponse;
      const singleUnmodified =
        stagedFiles.length === 1 &&
        stagedFiles[0].displayName.trim() === stagedFiles[0].originalFileName.trim();

      if (singleUnmodified) {
        result = await uploadDocument(
          stagedFiles[0].file,
          documentTitle.trim(),
          languageHint.trim() || undefined,
          workspaceId ?? undefined
        );
      } else {
        result = await uploadDocumentBatch(
          stagedFiles.map((item) => ({
            file: item.file,
            originalOrder: item.originalOrder,
            sortOrder: item.sortOrder,
            displayName: validateDisplayNameClient(item.displayName).normalized
          })),
          documentTitle.trim(),
          languageHint.trim() || undefined,
          workspaceId ?? undefined
        );
      }

      uploadSuccess = result;
      stagedFiles = [];
      nextOriginalOrder = 0;
      orderConfirmed = false;
      documentTitle = '';
      showBatchPreview = false;
      await onUploaded(result);
    } catch (e) {
      uploadError = e instanceof Error ? e.message : t("Upload failed.","Tải lên thất bại.");
    } finally {
      uploadLoading = false;
    }
  }
</script>

<section class="rounded-xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-6 space-y-5">
  <div>
    <h2 class="text-lg font-semibold text-slate-900 dark:text-slate-100">
      {t("Upload documents","Tải tài liệu")}
    </h2>
    <p class="text-xs text-slate-500 dark:text-slate-400 mt-1">
      {t("Upload a single file (up to 10 MB) or up to","Tải một tệp (tối đa 10 MB) hoặc tối đa")} {MAX_FILES_PER_UPLOAD} {t('files (25 MB total) to create a document collection. Originals stay available to download.', 'tệp (tổng tối đa 25 MB) để tạo bộ tài liệu. Bạn vẫn có thể tải xuống các tệp gốc.')}
    </p>
  </div>

  <form onsubmit={handleSubmit} class="space-y-4">
    <div
      role="region"
      aria-label={t("Multi-file document drop zone","Vùng thả nhiều tệp tài liệu")}
      ondragover={(e) => {
        e.preventDefault();
        dragOverDropZone = true;
      }}
      ondragleave={() => (dragOverDropZone = false)}
      ondrop={handleDropZoneDrop}
      class="border-2 border-dashed rounded-xl p-5 text-center transition-colors {dragOverDropZone
        ? 'border-blue-500 bg-blue-50/70 dark:bg-blue-950/30'
        : 'border-slate-300 dark:border-slate-700 hover:border-blue-400'}"
    >
      <input
        id="docMultiFiles"
        type="file"
        accept={SUPPORTED_UPLOAD_ACCEPT}
        multiple
        onchange={handleFileInputChange}
        disabled={uploadLoading}
        class="sr-only"
      />
      <p class="text-xs text-slate-600 dark:text-slate-300 mb-3">
        {t("Drag and drop","Kéo và thả")} <span class="font-mono font-semibold">.txt, .md, .pdf, .docx, .xlsx, .png, .jpg, .webp</span> {t("files here, or choose files below.","vào đây hoặc chọn tệp bên dưới.")}
      </p>
      <div class="flex flex-wrap justify-center gap-2">
        <label
          for="docMultiFiles"
          class="cursor-pointer px-4 py-2 text-xs font-semibold rounded-lg bg-blue-50 text-blue-700 hover:bg-blue-100 dark:bg-blue-950/50 dark:text-blue-300 {uploadLoading ? 'opacity-50 pointer-events-none' : ''}"
        >
          {t("Choose files","Chọn tệp")}
        </label>
        {#if stagedFiles.length > 0}
          <button
            type="button"
            onclick={clearStagedFiles}
            disabled={uploadLoading}
            class="px-3 py-2 text-xs font-medium rounded-lg border border-slate-300 dark:border-slate-700 text-slate-600 dark:text-slate-300 hover:bg-slate-100 dark:hover:bg-slate-800"
          >
            {t("Clear All (","Xóa tất cả (")}{stagedFiles.length})
          </button>
        {/if}
      </div>
    </div>

    {#if stagedFiles.length > 0}
      <div class="rounded-xl border border-slate-200 dark:border-slate-800 bg-slate-50/70 dark:bg-slate-800/30 p-4 space-y-3">
        <div class="flex flex-wrap items-center justify-between gap-2 text-xs">
          <span>
            {t("Staged:","Đã chọn")} <strong>{stagedFiles.length}</strong> / {MAX_FILES_PER_UPLOAD}
            · {t('Total', 'Tổng cộng')}: <strong>{formatByteSize(budget.totalBytes)}</strong> / {formatByteSize(stagedFiles.length > 1 ? MAX_MULTI_TOTAL_BYTES : MAX_SINGLE_FILE_BYTES)}
          </span>
          <div class="flex flex-wrap gap-1.5">
            <button
              type="button"
              onclick={() => (stagedFiles = sortStagedByNaturalOrder(stagedFiles, false))}
              disabled={uploadLoading || stagedFiles.length < 2}
              class="px-2.5 py-1 rounded border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-900 disabled:opacity-50"
            >
              {t("Natural A→Z","Tự nhiên A→Z")}
            </button>
            <button
              type="button"
              onclick={() => (stagedFiles = sortStagedByNaturalOrder(stagedFiles, true))}
              disabled={uploadLoading || stagedFiles.length < 2}
              class="px-2.5 py-1 rounded border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-900 disabled:opacity-50"
            >
              {t("Natural Z→A","Tự nhiên Z→A")}
            </button>
            <button
              type="button"
              onclick={() => (stagedFiles = restoreStagedOriginalOrder(stagedFiles))}
              disabled={uploadLoading || stagedFiles.length < 2}
              class="px-2.5 py-1 rounded border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-900 disabled:opacity-50"
            >
              {t("Original Order","Thứ tự gốc")}
            </button>
            <button
              type="button"
              onclick={() => (showBatchRename = !showBatchRename)}
              disabled={uploadLoading}
              class="px-2.5 py-1 rounded border border-blue-300 dark:border-blue-800 text-blue-700 dark:text-blue-300 bg-white dark:bg-slate-900"
            >
              {showBatchRename ? t('Hide Rename', 'Ẩn đổi tên') : t('Batch Rename', 'Đổi tên hàng loạt')}
            </button>
          </div>
        </div>

        {#if showBatchRename}
          <div class="p-3 rounded-lg border border-blue-200 dark:border-blue-900/60 bg-white dark:bg-slate-900 space-y-2 text-xs">
            <div class="grid grid-cols-1 sm:grid-cols-3 gap-2 items-end">
              <div>
                <label for="batchPrefix" class="block text-slate-500 mb-1">{t("Prefix","Tiền tố")}</label>
                <input id="batchPrefix" type="text" bind:value={batchPrefix} class="w-full px-2 py-1 rounded border border-slate-300 dark:border-slate-700 bg-transparent" />
              </div>
              <div>
                <label for="batchStart" class="block text-slate-500 mb-1">{t("Start #","Số bắt đầu")}</label>
                <input id="batchStart" type="number" min="0" bind:value={batchStartNumber} class="w-full px-2 py-1 rounded border border-slate-300 dark:border-slate-700 bg-transparent" />
              </div>
              <div class="flex gap-1.5">
                <button type="button" onclick={() => (showBatchPreview = !showBatchPreview)} class="px-2.5 py-1 rounded border border-slate-300 dark:border-slate-700">{t("Preview","Xem trước")}</button>
                <button type="button" onclick={applyBatchRename} disabled={Boolean(batchPreview.error)} class="px-2.5 py-1 rounded bg-blue-600 text-white disabled:opacity-50">{t("Apply","Áp dụng")}</button>
              </div>
            </div>
            {#if showBatchPreview && !batchPreview.error}
              <div class="max-h-28 overflow-y-auto pt-1 border-t border-slate-100 dark:border-slate-800 font-mono text-[11px] space-y-0.5">
                {#each batchPreview.items as p (p.uid)}
                  <div>#{p.sortOrder + 1} {p.currentDisplayName} → <span class="text-blue-600">{p.proposedDisplayName}</span></div>
                {/each}
              </div>
            {/if}
          </div>
        {/if}

        <div class="max-h-60 overflow-y-auto divide-y divide-slate-200 dark:divide-slate-800 rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900">
          {#each stagedFiles as item, idx (item.uid)}
            <div
              role="listitem"
              draggable={!uploadLoading}
              ondragstart={() => (draggedIndex = idx)}
              ondragover={(e) => e.preventDefault()}
              ondrop={() => {
                if (draggedIndex !== null && draggedIndex !== idx) {
                  stagedFiles = moveStagedItem(stagedFiles, draggedIndex, idx);
                }
                draggedIndex = null;
              }}
              class="p-2 flex flex-wrap items-center gap-2 text-xs"
            >
              <span class="px-1.5 py-0.5 rounded bg-slate-100 dark:bg-slate-800 font-mono">#{idx + 1}</span>
              <input
                type="text"
                aria-label={t('Display name for ', 'Tên hiển thị của ') + item.originalFileName}
                value={item.displayName}
                oninput={(e) => {
                  const val = (e.target as HTMLInputElement).value;
                  stagedFiles = stagedFiles.map((s) => (s.uid === item.uid ? { ...s, displayName: val } : s));
                }}
                disabled={uploadLoading}
                class="flex-1 min-w-[180px] px-2 py-1 rounded border border-slate-300 dark:border-slate-700 bg-transparent"
              />
              <span class="text-[11px] text-slate-500">{formatByteSize(item.file.size)}</span>
              <div class="flex items-center gap-1">
                <button type="button" onclick={() => (stagedFiles = moveStagedItem(stagedFiles, idx, idx - 1))} disabled={idx === 0 || uploadLoading} class="px-2 py-0.5 rounded border border-slate-200 dark:border-slate-700 disabled:opacity-40">↑</button>
                <button type="button" onclick={() => (stagedFiles = moveStagedItem(stagedFiles, idx, idx + 1))} disabled={idx === stagedFiles.length - 1 || uploadLoading} class="px-2 py-0.5 rounded border border-slate-200 dark:border-slate-700 disabled:opacity-40">↓</button>
                <button type="button" onclick={() => removeStagedFile(item.uid)} disabled={uploadLoading} class="px-2 py-0.5 rounded text-red-600 hover:bg-red-50 dark:hover:bg-red-950/30">✕</button>
              </div>
            </div>
          {/each}
        </div>

        {#if stagedFiles.length > 1}
          <label class="flex items-center gap-2 text-xs text-slate-700 dark:text-slate-300">
            <input type="checkbox" bind:checked={orderConfirmed} disabled={uploadLoading} />
            <span>{t("Confirm file order before locking collection chunks.","Xác nhận thứ tự tệp trước khi khóa các đoạn tài liệu.")}</span>
          </label>
        {/if}

        {#if !budget.valid}
          <div class="p-2.5 rounded-lg bg-red-50 dark:bg-red-950/30 border border-red-200 dark:border-red-900 text-xs text-red-700 dark:text-red-400">
            {#each budget.errors as err, idx (idx)}
              <div>{err}</div>
            {/each}
          </div>
        {/if}
      </div>
    {/if}

    <div class="grid grid-cols-1 sm:grid-cols-2 gap-4">
      <div>
        <label for="docTitle" class="block text-xs font-medium text-slate-700 dark:text-slate-300 mb-1">
          {t("Document Collection Title","Tên bộ tài liệu")}
        </label>
        <input
          id="docTitle"
          type="text"
          bind:value={documentTitle}
          placeholder={t("e.g. Q3 Architecture Specs & Notes","Ví dụ Đặc tả kiến trúc và ghi chú quý 3")}
          maxlength="512"
          disabled={uploadLoading}
          class="w-full px-3 py-2 border border-slate-300 dark:border-slate-700 rounded-lg bg-white dark:bg-slate-800 text-sm"
        />
      </div>

      <div>
        <label for="langHint" class="block text-xs font-medium text-slate-700 dark:text-slate-300 mb-1">
          {t("Encoding / Language Hint (Optional)","Gợi ý mã hóa hoặc ngôn ngữ (tùy chọn)")}
        </label>
        <select
          id="langHint"
          bind:value={languageHint}
          disabled={uploadLoading}
          class="w-full px-3 py-2 border border-slate-300 dark:border-slate-700 rounded-lg bg-white dark:bg-slate-800 text-sm"
        >
          <option value="">{t("Auto-detect UTF-8 / BOM","Tự nhận dạng UTF-8 / BOM")}</option>
          <option value="en">{t("English (en)","Tiếng Anh (en)")}</option>
          <option value="vi">{t("Vietnamese (vi)","Tiếng Việt (vi)")}</option>
          <option value="ja">{t("Japanese (Shift-JIS / UTF-8)","Tiếng Nhật (Shift-JIS / UTF-8)")}</option>
          <option value="zh-CN">{t("Simplified Chinese (GB18030)","Tiếng Trung giản thể (GB18030)")}</option>
          <option value="ko">{t("Korean (EUC-KR)","Tiếng Hàn (EUC-KR)")}</option>
        </select>
      </div>
    </div>

    {#if uploadError}
      <div class="p-3 bg-red-50 dark:bg-red-950/30 border border-red-200 dark:border-red-900 rounded-lg text-xs text-red-700 dark:text-red-400">
        {uploadError}
      </div>
    {/if}

    <button
      type="submit"
      disabled={!canSubmit}
      class="px-5 py-2.5 bg-blue-600 hover:bg-blue-700 text-white text-xs font-semibold rounded-lg disabled:opacity-50"
    >
      {#if uploadLoading}
        {t("Uploading & Chunking…", "Đang tải lên và chia đoạn…")}
      {:else}
        {stagedFiles.length > 1 ? t(`Upload ${stagedFiles.length} Files`, `Tải lên ${stagedFiles.length} tệp`) : t('Upload & Chunk Document', 'Tải lên và chia đoạn tài liệu')}
      {/if}
    </button>
  </form>

  {#if uploadSuccess}
    <div class="p-4 rounded-xl bg-emerald-50 dark:bg-emerald-950/30 border border-emerald-200 dark:border-emerald-900 text-xs space-y-1">
      <div class="font-semibold text-emerald-800 dark:text-emerald-300">
        {t("Uploaded \"","Đã tải \"")}{uploadSuccess.title}" ({uploadSuccess.sourceCount} {t('file(s)', 'tệp')}, {uploadSuccess.chunkCount} {t('chunks', 'đoạn')})
        {#if uploadSuccess.pendingOcrCount && uploadSuccess.pendingOcrCount > 0}
          · <span class="text-amber-700 dark:text-amber-300">{uploadSuccess.pendingOcrCount} {t('file(s) queued for OCR', 'tệp đang chờ nhận dạng ký tự')}</span>
        {/if}
      </div>
      <div class="font-mono text-[11px] text-emerald-700 dark:text-emerald-400">
        {t("Collection ID:","Mã bộ tài liệu")} {uploadSuccess.documentCollectionId}
      </div>
    </div>
  {/if}
</section>
