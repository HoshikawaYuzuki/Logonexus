<script lang="ts">
  import { t, dateLocale, enumLabel } from '#lib/i18n.svelte.js';
  import {
    convertFactToTask,
    createKnowledgeEntity,
    createKnowledgeFact,
    deleteKnowledgeEntity,
    deleteKnowledgeFact,
    extractKnowledge,
    getKnowledgeEntities,
    getKnowledgeFacts,
    updateKnowledgeEntity,
    updateKnowledgeFact
  } from '#lib/api/knowledgeApi.js';
  import type { KnowledgeEntityDto, KnowledgeFactDto } from '#lib/api/types.js';

  interface Props {
    documentCollectionId: string | null;
    documentTitle?: string;
    refreshKey?: number;
    onExtracted?: () => Promise<void> | void;
  }

  let { documentCollectionId, documentTitle, refreshKey = 0, onExtracted }: Props = $props();

  const ENTITY_CATEGORIES = ['Person', 'Project', 'Concept', 'Organization', 'System', 'Document', 'Other'];
  const FACT_TYPES = ['Decision', 'ActionItem', 'Definition', 'Constraint', 'Event', 'Other'];
  const FACT_STATUSES = ['Provisional', 'Confirmed', 'Conflicted'];

  let entities = $state<KnowledgeEntityDto[]>([]);
  let facts = $state<KnowledgeFactDto[]>([]);
  let loading = $state(false);
  let extracting = $state(false);
  let mutatingId = $state<string | null>(null);
  let convertingFactId = $state<string | null>(null);
  let error = $state<string | null>(null);
  let notice = $state<string | null>(null);

  let categoryFilter = $state('');
  let factTypeFilter = $state('');
  let statusFilter = $state('');
  let searchFilter = $state('');

  let showAddEntity = $state(false);
  let newEntityName = $state('');
  let newEntityCategory = $state('Concept');
  let newEntitySummary = $state('');

  let showAddFact = $state(false);
  let newFactKey = $state('');
  let newFactType = $state('Decision');
  let newFactSummary = $state('');

  function statusBadgeClass(status: string): string {
    if (status === 'Confirmed') {
      return 'bg-emerald-100 dark:bg-emerald-950/60 text-emerald-700 dark:text-emerald-300';
    }
    if (status === 'Conflicted') {
      return 'bg-red-100 dark:bg-red-950/60 text-red-700 dark:text-red-300';
    }
    return 'bg-slate-200 dark:bg-slate-800 text-slate-700 dark:text-slate-300';
  }

  async function loadKnowledge(docId: string) {
    loading = true;
    error = null;
    try {
      const [ent, fac] = await Promise.all([
        getKnowledgeEntities(docId, {
          category: categoryFilter || undefined,
          status: statusFilter || undefined,
          search: searchFilter.trim() || undefined
        }),
        getKnowledgeFacts(docId, {
          factType: factTypeFilter || undefined,
          status: statusFilter || undefined
        })
      ]);
      if (documentCollectionId === docId) {
        entities = ent;
        facts = fac;
      }
    } catch (e) {
      error = e instanceof Error ? e.message : t("Failed to load knowledge items.","Không tải được kiến thức.");
    } finally {
      loading = false;
    }
  }

  async function handleExtract() {
    if (!documentCollectionId) return;
    extracting = true;
    error = null;
    notice = null;
    try {
      const res = await extractKnowledge(documentCollectionId);
      notice = t(`Extracted ${res.extractedEntitiesCount} entities and ${res.extractedFactsCount} facts (${res.totalTokens.toLocaleString(dateLocale())} tokens, ${res.modelUsed}).`, `Đã trích xuất ${res.extractedEntitiesCount} thực thể và ${res.extractedFactsCount} thông tin (${res.totalTokens.toLocaleString(dateLocale())} token, ${res.modelUsed}).`);
      await loadKnowledge(documentCollectionId);
      await onExtracted?.();
    } catch (e) {
      error = e instanceof Error ? e.message : t("Knowledge extraction failed.","Trích xuất kiến thức thất bại.");
    } finally {
      extracting = false;
    }
  }

  async function runItemMutation(itemId: string, action: () => Promise<void>) {
    if (mutatingId) return;
    mutatingId = itemId;
    error = null;
    notice = null;
    try {
      await action();
    } catch (e) {
      error = e instanceof Error ? e.message : t("Knowledge update failed.","Cập nhật kiến thức thất bại.");
    } finally {
      mutatingId = null;
    }
  }

  function handleConfirmEntity(ent: KnowledgeEntityDto) {
    return runItemMutation(ent.id, async () => {
      const updated = await updateKnowledgeEntity(ent.id, {
        expectedVersion: ent.version,
        status: 'Confirmed',
        isLocked: true
      });
      entities = entities.map((x) => (x.id === ent.id ? updated : x));
      notice = t(`Confirmed & locked entity "${updated.canonicalName}".`, `Đã xác nhận và khóa thực thể "${updated.canonicalName}".`);
    });
  }

  function handleToggleEntityLock(ent: KnowledgeEntityDto) {
    return runItemMutation(ent.id, async () => {
      const updated = await updateKnowledgeEntity(ent.id, {
        expectedVersion: ent.version,
        isLocked: !ent.isLocked
      });
      entities = entities.map((x) => (x.id === ent.id ? updated : x));
    });
  }

  function handleDeleteEntity(ent: KnowledgeEntityDto) {
    return runItemMutation(ent.id, async () => {
      await deleteKnowledgeEntity(ent.id);
      entities = entities.filter((x) => x.id !== ent.id);
      notice = t(`Deleted entity "${ent.canonicalName}".`, `Đã xóa thực thể "${ent.canonicalName}".`);
    });
  }

  function handleConfirmFact(fact: KnowledgeFactDto) {
    return runItemMutation(fact.id, async () => {
      const updated = await updateKnowledgeFact(fact.id, {
        expectedVersion: fact.version,
        status: 'Confirmed',
        isLocked: true
      });
      facts = facts.map((x) => (x.id === fact.id ? updated : x));
      notice = t(`Confirmed & locked fact "${updated.factKey}".`, `Đã xác nhận và khóa thông tin "${updated.factKey}".`);
    });
  }

  function handleToggleFactLock(fact: KnowledgeFactDto) {
    return runItemMutation(fact.id, async () => {
      const updated = await updateKnowledgeFact(fact.id, {
        expectedVersion: fact.version,
        isLocked: !fact.isLocked
      });
      facts = facts.map((x) => (x.id === fact.id ? updated : x));
    });
  }

  function handleDeleteFact(fact: KnowledgeFactDto) {
    return runItemMutation(fact.id, async () => {
      await deleteKnowledgeFact(fact.id);
      facts = facts.filter((x) => x.id !== fact.id);
      notice = t(`Deleted fact "${fact.factKey}".`, `Đã xóa thông tin "${fact.factKey}".`);
    });
  }

  async function handleCreateManualEntity(event: SubmitEvent) {
    event.preventDefault();
    if (!documentCollectionId || !newEntityName.trim()) return;
    await runItemMutation('new-entity', async () => {
      const created = await createKnowledgeEntity({
        documentCollectionId,
        canonicalName: newEntityName.trim(),
        category: newEntityCategory,
        summary: newEntitySummary.trim() || undefined,
        status: 'Confirmed',
        isLocked: true
      });
      entities = [...entities, created];
      newEntityName = '';
      newEntitySummary = '';
      showAddEntity = false;
      notice = t(`Added manual entity "${created.canonicalName}".`, `Đã thêm thực thể thủ công "${created.canonicalName}".`);
    });
  }

  async function handleCreateManualFact(event: SubmitEvent) {
    event.preventDefault();
    if (!documentCollectionId || !newFactKey.trim() || !newFactSummary.trim()) return;
    await runItemMutation('new-fact', async () => {
      const created = await createKnowledgeFact({
        documentCollectionId,
        factKey: newFactKey.trim(),
        factType: newFactType,
        summary: newFactSummary.trim(),
        status: 'Confirmed',
        isLocked: true
      });
      facts = [...facts, created];
      newFactKey = '';
      newFactSummary = '';
      showAddFact = false;
      notice = t(`Added manual fact "${created.factKey}".`, `Đã thêm thông tin thủ công "${created.factKey}".`);
    });
  }

  async function handleConvertFactToTask(fact: KnowledgeFactDto) {
    if (convertingFactId || fact.convertedTaskItemId) return;
    convertingFactId = fact.id;
    error = null;
    notice = null;
    try {
      const createdTask = await convertFactToTask(fact.id);
      facts = facts.map((f) =>
        f.id === fact.id ? { ...f, convertedTaskItemId: createdTask.id } : f
      );
      notice = t(`Created task "${createdTask.title}" from ${enumLabel(fact.factType)}.`, `Đã tạo công việc "${createdTask.title}" từ thông tin.`);
    } catch (e) {
      error = e instanceof Error ? e.message : t("Unable to convert fact to task.","Không chuyển được dữ kiện thành công việc.");
    } finally {
      convertingFactId = null;
    }
  }

  $effect(() => {
    const id = documentCollectionId;
    const _refresh = refreshKey;
    const _cat = categoryFilter;
    const _ft = factTypeFilter;
    const _st = statusFilter;
    if (!id) {
      entities = [];
      facts = [];
      notice = null;
      return;
    }
    void loadKnowledge(id);
  });
</script>

{#if documentCollectionId}
  <section class="rounded-xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-5 space-y-4">
    <div class="flex flex-wrap items-center justify-between gap-3 border-b border-slate-100 dark:border-slate-800 pb-3">
      <div>
        <h3 class="text-base font-semibold text-slate-900 dark:text-slate-100">
          {t("Knowledge & action items","Kiến thức và mục hành động")}
        </h3>
        <p class="text-xs text-slate-500">
          {t("Document:","Tài liệu")} <strong>{documentTitle ?? documentCollectionId}</strong>
        </p>
      </div>
      <div class="flex flex-wrap items-center gap-2">
        <button
          type="button"
          onclick={() => (showAddEntity = !showAddEntity)}
          class="px-3 py-1.5 text-xs font-medium rounded-lg border border-slate-300 dark:border-slate-700 hover:bg-slate-50 dark:hover:bg-slate-800"
        >
          {showAddEntity ? t('Cancel Entity', 'Hủy thêm thực thể') : t('+ Entity', '+ Thực thể')}
        </button>
        <button
          type="button"
          onclick={() => (showAddFact = !showAddFact)}
          class="px-3 py-1.5 text-xs font-medium rounded-lg border border-slate-300 dark:border-slate-700 hover:bg-slate-50 dark:hover:bg-slate-800"
        >
          {showAddFact ? t('Cancel Fact', 'Hủy thêm thông tin') : t('+ Fact', '+ Thông tin')}
        </button>
        <button
          type="button"
          onclick={handleExtract}
          disabled={extracting}
          class="px-4 py-1.5 text-xs font-semibold rounded-lg bg-indigo-600 hover:bg-indigo-700 text-white disabled:opacity-50"
        >
          {extracting ? t('Extracting…', 'Đang trích xuất…') : t('Extract Knowledge', 'Trích xuất tri thức')}
        </button>
      </div>
    </div>

    <!-- Filter Bar -->
    <div class="grid grid-cols-1 sm:grid-cols-4 gap-2 text-xs">
      <select
        aria-label={t("Filter entity category","Lọc danh mục thực thể")}
        bind:value={categoryFilter}
        class="px-2.5 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-900"
      >
        <option value="">{t("All Categories","Tất cả danh mục")}</option>
        {#each ENTITY_CATEGORIES as cat (cat)}
          <option value={cat}>{enumLabel(cat)}</option>
        {/each}
      </select>
      <select
        aria-label={t("Filter fact type","Lọc loại dữ kiện")}
        bind:value={factTypeFilter}
        class="px-2.5 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-900"
      >
        <option value="">{t("All Fact Types","Tất cả loại dữ kiện")}</option>
        {#each FACT_TYPES as ft (ft)}
          <option value={ft}>{enumLabel(ft)}</option>
        {/each}
      </select>
      <select
        aria-label={t("Filter knowledge status","Lọc trạng thái kiến thức")}
        bind:value={statusFilter}
        class="px-2.5 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-900"
      >
        <option value="">{t("All Statuses","Tất cả trạng thái")}</option>
        {#each FACT_STATUSES as st (st)}
          <option value={st}>{enumLabel(st)}</option>
        {/each}
      </select>
      <div class="flex gap-1.5">
        <input
          type="text"
          aria-label={t("Search knowledge entities","Tìm thực thể kiến thức")}
          bind:value={searchFilter}
          placeholder={t("Search entities…","Tìm thực thể…")}
          class="flex-1 min-w-0 px-2.5 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-900"
        />
        <button
          type="button"
          onclick={() => documentCollectionId && void loadKnowledge(documentCollectionId)}
          class="px-2.5 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 hover:bg-slate-50 dark:hover:bg-slate-800"
        >
          {t("Apply","Áp dụng")}
        </button>
      </div>
    </div>

    {#if showAddEntity}
      <form onsubmit={handleCreateManualEntity} class="p-3 rounded-lg border border-blue-200 dark:border-blue-900/60 bg-blue-50/40 dark:bg-blue-950/20 grid grid-cols-1 sm:grid-cols-4 gap-2 text-xs">
        <input type="text" required bind:value={newEntityName} placeholder={t("Canonical name","Tên chuẩn")} class="px-2.5 py-1.5 rounded border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-900" />
        <select bind:value={newEntityCategory} class="px-2.5 py-1.5 rounded border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-900">
          {#each ENTITY_CATEGORIES as cat (cat)}
            <option value={cat}>{enumLabel(cat)}</option>
          {/each}
        </select>
        <input type="text" bind:value={newEntitySummary} placeholder={t("Summary (optional)","Tóm tắt (tùy chọn)")} class="px-2.5 py-1.5 rounded border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-900" />
        <button type="submit" disabled={mutatingId === 'new-entity'} class="px-3 py-1.5 rounded bg-blue-600 text-white font-semibold disabled:opacity-50">
          {t("Save Entity","Lưu thực thể")}
        </button>
      </form>
    {/if}

    {#if showAddFact}
      <form onsubmit={handleCreateManualFact} class="p-3 rounded-lg border border-indigo-200 dark:border-indigo-900/60 bg-indigo-50/40 dark:bg-indigo-950/20 grid grid-cols-1 sm:grid-cols-4 gap-2 text-xs">
        <input type="text" required bind:value={newFactKey} placeholder={t("Fact key / title","Mã hoặc tên dữ kiện")} class="px-2.5 py-1.5 rounded border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-900" />
        <select bind:value={newFactType} class="px-2.5 py-1.5 rounded border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-900">
          {#each FACT_TYPES as ft (ft)}
            <option value={ft}>{enumLabel(ft)}</option>
          {/each}
        </select>
        <input type="text" required bind:value={newFactSummary} placeholder={t("Fact summary","Tóm tắt dữ kiện")} class="px-2.5 py-1.5 rounded border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-900" />
        <button type="submit" disabled={mutatingId === 'new-fact'} class="px-3 py-1.5 rounded bg-indigo-600 text-white font-semibold disabled:opacity-50">
          {t("Save Fact","Lưu dữ kiện")}
        </button>
      </form>
    {/if}

    {#if notice}
      <div class="p-3 rounded-lg bg-emerald-50 dark:bg-emerald-950/30 border border-emerald-200 dark:border-emerald-900 text-xs text-emerald-700 dark:text-emerald-300">
        {notice}
      </div>
    {/if}

    {#if error}
      <div class="p-3 rounded-lg bg-red-50 dark:bg-red-950/30 border border-red-200 dark:border-red-900 text-xs text-red-700 dark:text-red-400">
        {error}
      </div>
    {/if}

    {#if loading}
      <p class="text-xs text-slate-500">{t("Loading knowledge entities & facts…","Đang tải thực thể và dữ kiện…")}</p>
    {:else}
      <div class="grid grid-cols-1 lg:grid-cols-2 gap-4">
        <div class="space-y-2">
          <h4 class="text-xs font-semibold uppercase tracking-wide text-slate-500">
            {t("Entities (","Thực thể (")}{entities.length})
          </h4>
          {#if entities.length === 0}
            <p class="text-xs text-slate-400 italic">{t("No entities extracted yet.","Chưa trích xuất thực thể.")}</p>
          {:else}
            <div class="space-y-2 max-h-96 overflow-y-auto pr-1">
              {#each entities as ent (ent.id)}
                <div class="p-3 rounded-lg border border-slate-100 dark:border-slate-800 bg-slate-50/70 dark:bg-slate-800/40 text-xs space-y-1.5">
                  <div class="flex flex-wrap items-center justify-between gap-2">
                    <span class="font-semibold text-slate-900 dark:text-slate-100">{ent.canonicalName}</span>
                    <div class="flex flex-wrap items-center gap-1">
                      <span class="px-2 py-0.5 rounded bg-blue-100 dark:bg-blue-950/60 text-blue-700 dark:text-blue-300 text-[10px]">
                        {enumLabel(ent.category)}
                      </span>
                      <span class="px-2 py-0.5 rounded text-[10px] {statusBadgeClass(ent.status)}">
                        {enumLabel(ent.status)}
                      </span>
                      {#if ent.isLocked}
                        <span class="px-1.5 py-0.5 rounded bg-amber-100 dark:bg-amber-950/60 text-amber-800 dark:text-amber-300 text-[10px]">
                          {t("Locked","Đã khóa")}
                        </span>
                      {/if}
                      <span class="text-[10px] font-mono text-slate-400">v{ent.version}</span>
                    </div>
                  </div>
                  {#if ent.summary}<p class="text-slate-600 dark:text-slate-300">{ent.summary}</p>{/if}
                  {#if ent.conflictDetails}
                    <p class="text-[11px] text-red-600 dark:text-red-400">{ent.conflictDetails}</p>
                  {/if}
                  {#if ent.evidenceQuote}
                    <blockquote class="border-l-2 border-indigo-400 pl-2 text-[11px] italic text-slate-500">
                      “{ent.evidenceQuote}” ({t("chunk", "đoạn")} #{ent.evidenceChunkOrder ?? 0})
                    </blockquote>
                  {/if}
                  <div class="pt-1 flex flex-wrap items-center justify-end gap-1.5">
                    {#if ent.status !== 'Confirmed'}
                      <button
                        type="button"
                        onclick={() => handleConfirmEntity(ent)}
                        disabled={mutatingId === ent.id}
                        class="px-2 py-0.5 rounded bg-emerald-600 hover:bg-emerald-700 text-white text-[11px] font-medium disabled:opacity-50"
                      >
                        {t("Confirm","Xác nhận")}
                      </button>
                    {/if}
                    <button
                      type="button"
                      onclick={() => handleToggleEntityLock(ent)}
                      disabled={mutatingId === ent.id}
                      class="px-2 py-0.5 rounded border border-slate-300 dark:border-slate-700 text-[11px] disabled:opacity-50"
                    >
                      {ent.isLocked ? t('Unlock', 'Mở khóa') : t('Lock', 'Khóa')}
                    </button>
                    <button
                      type="button"
                      onclick={() => handleDeleteEntity(ent)}
                      disabled={mutatingId === ent.id}
                      class="px-2 py-0.5 rounded text-red-600 hover:bg-red-50 dark:hover:bg-red-950/30 text-[11px] disabled:opacity-50"
                    >
                      {t("Delete","Xóa")}
                    </button>
                  </div>
                </div>
              {/each}
            </div>
          {/if}
        </div>

        <div class="space-y-2">
          <h4 class="text-xs font-semibold uppercase tracking-wide text-slate-500">
            {t("Facts & Action Items (","Dữ kiện và mục hành động (")}{facts.length})
          </h4>
          {#if facts.length === 0}
            <p class="text-xs text-slate-400 italic">{t("No facts or action items extracted yet.","Chưa trích xuất dữ kiện hay mục hành động.")}</p>
          {:else}
            <div class="space-y-2 max-h-96 overflow-y-auto pr-1">
              {#each facts as fact (fact.id)}
                <div class="p-3 rounded-lg border border-slate-100 dark:border-slate-800 bg-slate-50/70 dark:bg-slate-800/40 text-xs space-y-1.5">
                  <div class="flex flex-wrap items-center justify-between gap-2">
                    <span class="font-semibold text-slate-900 dark:text-slate-100">{fact.factKey}</span>
                    <div class="flex flex-wrap items-center gap-1">
                      {#if fact.suggestedDueDate}
                        <span class="px-1.5 py-0.5 rounded bg-amber-100 dark:bg-amber-950/60 text-amber-800 dark:text-amber-300 text-[10px] font-mono">
                          {t("Due:","Hạn")} {fact.suggestedDueDate.slice(0, 10)}
                        </span>
                      {/if}
                      <span class="px-2 py-0.5 rounded bg-indigo-100 dark:bg-indigo-950/60 text-indigo-700 dark:text-indigo-300 text-[10px]">
                        {enumLabel(fact.factType)}
                      </span>
                      <span class="px-2 py-0.5 rounded text-[10px] {statusBadgeClass(fact.status)}">
                        {enumLabel(fact.status)}
                      </span>
                      {#if fact.isLocked}
                        <span class="px-1.5 py-0.5 rounded bg-amber-100 dark:bg-amber-950/60 text-amber-800 dark:text-amber-300 text-[10px]">
                          {t("Locked","Đã khóa")}
                        </span>
                      {/if}
                      <span class="text-[10px] font-mono text-slate-400">v{fact.version}</span>
                    </div>
                  </div>
                  <p class="text-slate-600 dark:text-slate-300">{fact.summary}</p>
                  {#if fact.conflictDetails}
                    <p class="text-[11px] text-red-600 dark:text-red-400">{fact.conflictDetails}</p>
                  {/if}
                  {#if fact.evidenceQuote}
                    <blockquote class="border-l-2 border-emerald-400 pl-2 text-[11px] italic text-slate-500">
                      “{fact.evidenceQuote}” ({t("chunk", "đoạn")} #{fact.evidenceChunkOrder ?? 0})
                    </blockquote>
                  {/if}
                  <div class="pt-1 flex flex-wrap items-center justify-end gap-1.5">
                    {#if fact.status !== 'Confirmed'}
                      <button
                        type="button"
                        onclick={() => handleConfirmFact(fact)}
                        disabled={mutatingId === fact.id}
                        class="px-2 py-0.5 rounded bg-emerald-600 hover:bg-emerald-700 text-white text-[11px] font-medium disabled:opacity-50"
                      >
                        {t("Confirm","Xác nhận")}
                      </button>
                    {/if}
                    <button
                      type="button"
                      onclick={() => handleToggleFactLock(fact)}
                      disabled={mutatingId === fact.id}
                      class="px-2 py-0.5 rounded border border-slate-300 dark:border-slate-700 text-[11px] disabled:opacity-50"
                    >
                      {fact.isLocked ? t('Unlock', 'Mở khóa') : t('Lock', 'Khóa')}
                    </button>
                    <button
                      type="button"
                      onclick={() => handleDeleteFact(fact)}
                      disabled={mutatingId === fact.id}
                      class="px-2 py-0.5 rounded text-red-600 hover:bg-red-50 dark:hover:bg-red-950/30 text-[11px] disabled:opacity-50"
                    >
                      {t("Delete","Xóa")}
                    </button>
                    {#if fact.convertedTaskItemId}
                      <a
                        href={`/tasks?taskId=${encodeURIComponent(fact.convertedTaskItemId)}`}
                        class="px-2 py-0.5 rounded bg-emerald-100 dark:bg-emerald-950/60 text-emerald-700 dark:text-emerald-300 text-[11px] font-medium hover:underline"
                      >
                        {t("Task Linked → Open in Tasks","Đã liên kết → Mở công việc")}
                      </a>
                    {:else}
                      <button
                        type="button"
                        onclick={() => handleConvertFactToTask(fact)}
                        disabled={convertingFactId === fact.id}
                        class="px-2.5 py-1 rounded bg-blue-600 hover:bg-blue-700 text-white text-[11px] font-medium disabled:opacity-50"
                      >
                        {convertingFactId === fact.id ? t("Creating Task…","Đang tạo công việc…") : t("Convert to Task","Chuyển thành công việc")}
                      </button>
                    {/if}
                  </div>
                </div>
              {/each}
            </div>
          {/if}
        </div>
      </div>
    {/if}
  </section>
{/if}
