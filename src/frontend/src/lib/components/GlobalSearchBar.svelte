<script lang="ts">
  import { t, dateLocale, enumLabel } from '#lib/i18n.svelte.js';
  import { tick } from 'svelte';
  import Search from '@lucide/svelte/icons/search';
  import X from '@lucide/svelte/icons/x';
  import ArrowUpRight from '@lucide/svelte/icons/arrow-up-right';
  import { searchWorkspace } from '#lib/api/assistantApi.js';
  import type { SearchResponseDto, SearchScope } from '#lib/api/types.js';
  import { getSearchResultHref } from '#lib/utils/assistantHelpers.js';
  let { workspaceId = null }: { workspaceId?: string | null } = $props();
  let query = $state('');
  let scope = $state<SearchScope>('all');
  let semantic = $state(false);
  let busy = $state(false);
  let error = $state<string | null>(null);
  let response = $state<SearchResponseDto | null>(null);
  let dialog: HTMLDialogElement;
  let input: HTMLInputElement;
  let generation = 0;
  async function showSearch() {
    dialog.showModal();
    await tick();
    input.focus();
  }
  function clearSearch() {
    generation++;
    query = '';
    response = null;
    error = null;
    busy = false;
    input.focus();
  }
  async function runSearch(event: SubmitEvent) {
    event.preventDefault();
    if (!query.trim()) return;
    const version = ++generation;
    busy = true;
    error = null;
    try {
      const result = await searchWorkspace({
        q: query.trim(),
        scope,
        workspaceId: workspaceId ?? undefined,
        semantic,
        limit: 12
      });
      if (version === generation) response = result;
    } catch (e) {
      if (version === generation) {
        error = e instanceof Error ? e.message : t("Workspace search failed.","Tìm kiếm thất bại.");
        response = null;
      }
    } finally {
      if (version === generation) busy = false;
    }
  }
  function handleKeydown(event: KeyboardEvent) {
    if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'k') {
      event.preventDefault();
      if (dialog.open) input.focus();
      else if (document.querySelector("dialog[open]")) return;
      else void showSearch();
    }
    if (dialog.open && ['ArrowDown', 'ArrowUp'].includes(event.key)) {
      const links = Array.from(dialog.querySelectorAll<HTMLAnchorElement>('a[data-result]'));
      if (!links.length) return;
      event.preventDefault();
      const index = links.indexOf(document.activeElement as HTMLAnchorElement);
      links[(index + (event.key === 'ArrowDown' ? 1 : -1) + links.length) % links.length].focus();
    }
  }
</script>

<svelte:window onkeydown={handleKeydown} />
<button type="button" class="search-trigger" aria-label={t("Search workspace","Tìm trong không gian")} onclick={showSearch}>
  <Search size={17} strokeWidth={1.8} />
  <span class="search-label">{t("Search workspace","Tìm trong không gian")}</span>
  <kbd class="search-shortcut">Ctrl / ⌘ K</kbd>
</button>
<dialog
  bind:this={dialog}
  class="search-dialog fluent-acrylic"
  aria-labelledby="search-title"
  onclick={(event) => {
    if (event.target === dialog) dialog.close();
  }}
  onkeydown={(event) => {
    if (event.key === 'Escape') dialog.close();
  }}
>
  <div class="p-5 sm:p-6">
    <div class="flex items-center justify-between mb-5">
      <div>
        <h2 id="search-title" class="font-semibold text-lg text-slate-900">{t("Search workspace","Tìm trong không gian")}</h2>
        <p class="text-sm text-slate-500 mt-1">{t("Find your tasks, notes, and documents.","Tìm công việc, ghi chú và tài liệu.")}</p>
      </div>
      <button type="button" class="icon-btn" aria-label={t("Close search", "Đóng tìm kiếm")} onclick={() => dialog.close()}
        ><X size={18} /></button
      >
    </div>
    <form role="search" onsubmit={runSearch} class="space-y-3">
      <div
        class="flex items-center gap-2 rounded-xl border border-slate-300 p-2 focus-within:ring-2 focus-within:ring-[var(--accent)]"
      >
        <Search size={18} class="text-slate-400 shrink-0" />
        <input
          bind:this={input}
          type="search"
          bind:value={query}
          aria-label={t("Search workspace","Tìm trong không gian")}
          placeholder={t("What are you looking for?","Bạn đang tìm gì?")}
          class="min-w-0 flex-1 !border-0 !shadow-none !ring-0"
        />
        {#if query}<button type="button" aria-label={t("Clear search", "Xóa tìm kiếm")} class="icon-btn" onclick={clearSearch}
            ><X size={16} /></button
          >{/if}
        <button type="submit" class="btn-primary" disabled={busy || !query.trim()}
          >{busy ? t("Searching…","Đang tìm…") : t("Search","Tìm kiếm")}</button
        >
      </div>
      <div class="flex flex-wrap items-center justify-between gap-3 text-sm">
        <select bind:value={scope} aria-label={t("Search scope", "Phạm vi tìm kiếm")}
          ><option value="all">{t("All content","Mọi nội dung")}</option><option value="tasks">{t("Tasks","Công việc")}</option><option
            value="notes">{t("Notes","Ghi chú")}</option
          ><option value="documents">{t("Documents","Tài liệu")}</option></select
        >
        <label class="flex items-center gap-2 text-slate-600"
          ><input type="checkbox" bind:checked={semantic} />{t("Use AI semantic search","Tìm theo ngữ nghĩa bằng AI")}</label
        >
      </div>
    </form>
    <div class="mt-5 border-t border-slate-100 pt-4" aria-live="polite" aria-busy={busy}>
      {#if error}<p class="text-sm text-red-600" role="alert">{error}</p>
      {:else if busy}<p class="py-8 text-center text-sm text-slate-500">{t("Searching accessible workspace content…","Đang tìm nội dung bạn có quyền truy cập…")}</p>
      {:else if response}
        <p class="text-xs text-slate-500 mb-3">
          {t(`${response.results.length} results for`, `${response.results.length} kết quả cho`)} “{response.query}”
        </p>
        {#if response.results.length === 0}<div class="empty-state py-8">
            <p class="font-medium">{t("No results found","Không có kết quả")}</p>
            <p class="mt-1 text-sm text-slate-500">{t("Try another keyword or search all content.","Thử từ khóa khác hoặc tìm trên mọi nội dung.")}</p>
          </div>{/if}
        <div class="max-h-[48vh] overflow-y-auto space-y-1">
          {#each response.results as item (`${item.itemType}:${item.id}`)}
            <a
              data-result
              href={getSearchResultHref(item)}
              onclick={() => dialog.close()}
              class="group block rounded-xl p-3 hover:bg-slate-50 focus:bg-[var(--tint)]"
            >
              <div class="flex items-center gap-3">
                <span class="text-[11px] rounded-md bg-[var(--tint)] px-2 py-1 text-[var(--accent)]"
                  >{enumLabel(item.itemType === 'DocumentChunk' ? 'Document' : item.itemType)}</span
                ><span class="truncate font-medium text-sm text-slate-900 flex-1">{item.title}</span
                ><ArrowUpRight size={16} class="text-slate-400" />
              </div>
              <p class="line-clamp-2 text-sm text-slate-500 mt-2">{item.snippet}</p>
              {#if item.sourceFileName}<p class="text-xs text-slate-400 mt-1">
                  {item.sourceFileName}
                </p>{/if}
            </a>
          {/each}
        </div>
      {:else}<p class="py-8 text-center text-sm text-slate-500">{t("Start with a title, keyword, or phrase.","Nhập tiêu đề, từ khóa hoặc cụm từ.")}</p>{/if}
    </div>
    <p class="mt-4 text-xs text-slate-400">{t("↑ ↓ to navigate results · Enter to open · Esc to close","↑ ↓ để chọn kết quả · Enter để mở · Esc để đóng")}</p>
  </div>
</dialog>

<style>
  .search-trigger {
    display: flex;
    align-items: center;
    gap: 10px;
    width: 100%;
    max-width: 420px;
    min-width: 0;
    white-space: nowrap;
    height: 40px;
    padding: 0 12px;
    border: 1px solid var(--line);
    border-radius: 6px;
    background: color-mix(in srgb, var(--paper) 70%, transparent);
    border-bottom-color: color-mix(in srgb, var(--ink) 35%, var(--line));
    color: var(--muted);
    font-size: 13px;
  }
  .search-trigger:hover {
    border-color: var(--muted);
    background: var(--paper);
  }
  .search-label {
    flex: 1;
    text-align: left;
    min-width: 0;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
  }
  .search-shortcut {
    flex-shrink: 0;
    font-size: 11px;
    padding: 3px 5px;
    border: 1px solid var(--line);
    background: var(--paper);
    border-radius: 4px;
  }
  .search-dialog {
    width: min(680px, calc(100vw - 24px));
    max-height: 90vh;
    margin: auto;
    padding: 0;
    border: 1px solid var(--line);
    border-radius: 12px;
    background: var(--paper);
    box-shadow: var(--pop);
  }
  .search-dialog::backdrop {
    background: rgb(0 0 0 / 40%);
  }
  @media (max-width: 1280px) {
    .search-shortcut { display: none; }
    .search-trigger { gap: 8px; padding-inline: 10px; }
  }
  @media (max-width: 700px) {
    .search-label { display: none; }
    .search-trigger { justify-content: center; padding-inline: 0; border: none; background: transparent; }
  }
</style>
