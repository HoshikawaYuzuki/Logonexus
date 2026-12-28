<script lang="ts">
  import { t, dateLocale, enumLabel } from '#lib/i18n.svelte.js';
  import { getNoteHistory, restoreNoteRevision, type NoteRevision } from '#lib/api/notesApi.js';
  let revisions = $state<NoteRevision[]>([]);
  let selectedRevision = $state<NoteRevision | null>(null);
  let historyDialog: HTMLDialogElement;
  let templates = $derived({
    meeting: { title: t("Meeting minutes","Biên bản cuộc họp"), content: t('# Meeting minutes\n\n## Date and attendees\n\n## Agenda\n\n## Decisions\n\n## Action items\n- [ ] Action · Owner · Due date\n',"# Biên bản cuộc họp\n\n## Ngày và người tham dự\n\n## Nội dung họp\n\n## Quyết định\n\n## Việc cần làm\n- [ ] Công việc · Phụ trách · Thời hạn\n") },
    lesson: { title: t("Class notes","Ghi chú bài học"), content: t('# Class notes\n\n## Subject and date\n\n## Learning goals\n\n## Key ideas\n\n## Examples\n\n## Questions and homework\n- [ ] \n',"# Ghi chú bài học\n\n## Môn học và ngày\n\n## Mục tiêu\n\n## Ý chính\n\n## Ví dụ\n\n## Câu hỏi và bài tập\n- [ ] \n") },
    week: { title: t("Weekly plan","Kế hoạch tuần"), content: t('# Weekly plan\n\n## Week of\n\n## Priorities\n- [ ] \n\n## Monday\n\n## Tuesday\n\n## Wednesday\n\n## Thursday\n\n## Friday\n\n## Review\n',"# Kế hoạch tuần\n\n## Tuần bắt đầu\n\n## Ưu tiên\n- [ ] \n\n## Thứ hai\n\n## Thứ ba\n\n## Thứ tư\n\n## Thứ năm\n\n## Thứ sáu\n\n## Nhìn lại\n") }
  });
  function applyTemplate(key: keyof typeof templates) {
    detailRequest++;
    if (!canWrite || !confirmDiscard()) return;
    selectedNoteId = null; syncDraftFromNote(null); isNewDraft = true;
    draftTitle = templates[key].title; draftContent = templates[key].content;
    editorMode = 'edit';
  }
  function downloadMarkdown() {
    const blob = new Blob(['# ' + draftTitle + '\n\n' + draftContent], { type: 'text/markdown;charset=utf-8' });
    const url = URL.createObjectURL(blob); const a = document.createElement('a');
    a.href = url; a.download = (draftTitle.replace(/[^a-zA-Z0-9 _-]/g, '').trim().slice(0,80) || 'note') + '.md';
    a.click(); setTimeout(() => URL.revokeObjectURL(url), 1000);
  }
  async function openHistory() {
    if (!selectedNote) return;
    error = null; selectedRevision = null;
    const generation = scopeGeneration;
    const noteId = selectedNote.id;
    try { const items = await getNoteHistory(noteId); if (generation !== scopeGeneration || selectedNoteId !== noteId) return; revisions = items; historyDialog.showModal(); }
    catch (e) { if (generation !== scopeGeneration) return; error = e instanceof Error ? e.message : t("Unable to load history.","Không tải được lịch sử."); }
  }
  async function restoreVersion() {
    if (!canWrite || !selectedNote || !selectedRevision || !confirmDiscard()) return;
    const operationGeneration = scopeGeneration;
    notesMutation += 1;
    detailRequest++;
    busy = true;
    try {
      const updated = await restoreNoteRevision(selectedNote.id, selectedRevision.id, selectedNote.updatedAt);
      if (operationGeneration !== scopeGeneration) return;
      notes = notes.map(n => n.id === updated.id ? updated : n); syncDraftFromNote(updated);
      historyDialog.close(); notice = t("Version restored. Your previous version remains in history.","Đã khôi phục. Phiên bản trước vẫn còn trong lịch sử.");
    } catch(e) { if (operationGeneration !== scopeGeneration) return; error = e instanceof Error ? e.message : t("Restore failed.","Khôi phục thất bại."); }
    finally { if (operationGeneration === scopeGeneration) busy = false; }
  }

  import { onMount, onDestroy, untrack } from 'svelte';
  import { ApiHttpError } from '#lib/api/http.js';
  import { loadWorkspaceNoteBrowser } from '#lib/api/navigationData.js';
  import FileText from '@lucide/svelte/icons/file-text';
  import Plus from '@lucide/svelte/icons/plus';
  import { afterNavigate, beforeNavigate, replaceState } from '$app/navigation';
  import { page } from '$app/state';
  import { summarizeNote } from '#lib/api/assistantApi.js';
  import { getLoginUrl } from '#lib/api/authApi.js';
  import { createNote, deleteNote, getNote, loadNoteBrowser, type NoteSummaryDto, updateNote } from '#lib/api/notesApi.js';
  import { createTask } from '#lib/api/tasksApi.js';
  import type {
    NoteDto,
    NoteSummarizeResponseDto,
    ProjectDto,
    SuggestedActionItemDto,
    WorkspaceDto
  } from '#lib/api/types.js';
  import { listProjects } from '#lib/api/workspaceApi.js';
  import { workspaceSession } from '#lib/stores/session.svelte.js';
  import {
    extractUniqueTags,
    parseMarkdownBlocks,
    parseTagInput,
    type MarkdownInlineToken
  } from '#lib/utils/workspaceHelpers.js';

  let workspace = $state<WorkspaceDto | null>(null);
  let projects = $state<ProjectDto[]>([]);
  let notes = $state<NoteSummaryDto[]>([]);
  let selectedDetail = $state<NoteDto | null>(null);
  let detailRequest = 0;
  let selectedNoteId = $state<string | null>(null);

  let searchQuery = $state('');
  let pinnedOnly = $state(false);
  let projectFilter = $state('');
  let activeTagFilter = $state<string | null>(null);
  let editorMode = $state<'split' | 'edit' | 'preview'>('edit');
  let isNewDraft = $state(false);
  let navigationDiscardApproved = false;

  let draftTitle = $state('');
  let draftContent = $state('');
  let draftTagsInput = $state('');
  let draftProjectId = $state('');
  let draftIsPinned = $state(false);

  let loading = $state(false);
  let busy = $state(false);
  let aiBusy = $state(false);
  let error = $state<string | null>(null);
  let notice = $state<string | null>(null);
  let summaryResult = $state<NoteSummarizeResponseDto | null>(null);
  let createdTaskIdsByIdx = $state<Record<number, string>>({});

  let allTags = $derived(extractUniqueTags(notes));

  let filteredNotes = $derived.by(() => {
    return notes.filter((n) => {
      if (pinnedOnly && !n.isPinned) return false;
      if (projectFilter && n.projectId !== projectFilter) return false;
      if (activeTagFilter && !n.tags.some((t) => t.toLowerCase() === activeTagFilter?.toLowerCase())) {
        return false;
      }
      return true;
    });
  });

  let selectedNote = $derived(selectedDetail?.id === selectedNoteId ? selectedDetail : null);
  let hasUnsavedChanges = $derived(
    isNewDraft ||
      (!!selectedNote &&
        (draftTitle !== selectedNote.title ||
          draftContent !== selectedNote.content ||
          draftTagsInput !== selectedNote.tags.join(', ') ||
          draftProjectId !== (selectedNote.projectId ?? '') ||
          draftIsPinned !== selectedNote.isPinned))
  );
  let previewBlocks = $derived(parseMarkdownBlocks(draftContent));

  function syncDraftFromNote(note: NoteDto | null) {
    selectedDetail = note;
    if (!note) {
      draftTitle = '';
      draftContent = '';
      draftTagsInput = '';
      draftProjectId = '';
      draftIsPinned = false;
      return;
    }
    draftTitle = note.title;
    draftContent = note.content;
    draftTagsInput = note.tags.join(', ');
    draftProjectId = note.projectId ?? '';
    draftIsPinned = note.isPinned;
  }

  async function selectNote(note: NoteSummaryDto) {
    const request = ++detailRequest;
    if (busy || (note.id === selectedNoteId && !isNewDraft)) return false;
    if (!confirmDiscard()) return false;
    const generation = scopeGeneration;
    const beforeTitle = draftTitle;
    const beforeContent = draftContent;
    const beforeTags = draftTagsInput;
    const beforeProject = draftProjectId;
    const beforePinned = draftIsPinned;
    try {
      const detail = await getNote(note.id);
      if (generation !== scopeGeneration || request !== detailRequest || draftTitle !== beforeTitle || draftContent !== beforeContent || draftTagsInput !== beforeTags || draftProjectId !== beforeProject || draftIsPinned !== beforePinned) return false;
      isNewDraft = false;
      selectedNoteId = detail.id;
      notice = null; summaryResult = null; createdTaskIdsByIdx = {};
      syncDraftFromNote(detail);
      return true;
    } catch {
      if (generation === scopeGeneration && request === detailRequest) error = t('Unable to load note.', 'Không tải được ghi chú.');
      return false;
    }
  }

  let scopeGeneration = 0;
  let notesMutation = 0;
  function loadScope(userId: string, targetWorkspace: WorkspaceDto, generation: number) {
    workspace = targetWorkspace;
    const current = () => generation === scopeGeneration && workspaceSession.user?.id === userId && workspaceSession.activeWorkspaceId === targetWorkspace.id;
    loading = true;
    const mutation = notesMutation;
    void loadWorkspaceNoteBrowser(userId, targetWorkspace.id, page.url.searchParams.get('noteId') ?? undefined).then(result => {
      if (!current() || mutation !== notesMutation || searchQuery.trim()) return;
      notes = result.notes;
      if (page.url.searchParams.get('new') === '1' && canWrite) handleCreateNote();
      else if (!hasUnsavedChanges && !busy) {
        selectedNoteId = result.selected?.id ?? null;
        syncDraftFromNote(result.selected);
      }
    }).catch(() => { if (current()) error = t('Failed to load notes.', 'Không tải được ghi chú.'); })
      .finally(() => { if (current()) loading = false; });
    void listProjects({ workspaceId: targetWorkspace.id }).then(items => {
      if (current()) projects = items;
    }).catch(() => { if (current()) error = t('Failed to load projects.', 'Không tải được dự án.'); });
  }

  let searchRequest = 0;
  let previousSearch = '';
  let lastSearchMutation = 0;
  $effect(() => {
    const request = ++searchRequest;
    const query = searchQuery.trim();
    const userId = workspaceSession.user?.id;
    const ws = workspaceSession.activeWorkspaceId;
    const mutation = notesMutation;
    const mutating = busy;
    let cancelled = false;
    if (!userId || !ws || workspaceSession.loading || mutating) return;
    const refreshList = !!query || !!previousSearch || mutation !== lastSearchMutation;
    previousSearch = query;
    lastSearchMutation = mutation;
    if (!refreshList) return;
    const timer = setTimeout(() => {
      void loadNoteBrowser(ws, undefined, query || undefined, false).then(result => {
        if (!cancelled && request === searchRequest && mutation === notesMutation
          && workspaceSession.activeWorkspaceId === ws && workspaceSession.user?.id === userId) notes = result.notes;
      }).catch(() => {
        if (!cancelled && request === searchRequest && mutation === notesMutation
          && workspaceSession.activeWorkspaceId === ws && workspaceSession.user?.id === userId)
          error = t('Search failed.', 'Không tìm được ghi chú.');
      });
    }, query ? 200 : 0);
    return () => { cancelled = true; clearTimeout(timer); };
  });

  function confirmDiscard() {
    if (navigationDiscardApproved) {
      navigationDiscardApproved = false;
      return true;
    }
    return !hasUnsavedChanges || window.confirm(t("Discard your unsaved changes?","Bỏ các thay đổi chưa lưu?"));
  }

  function handleCreateNote() {
    detailRequest++;
    if (!canWrite || busy) return;
    if (!confirmDiscard()) return;
    const cleanUrl = new URL(page.url.href);
    cleanUrl.searchParams.delete('new');
    cleanUrl.searchParams.delete('noteId');
    replaceState(cleanUrl, page.state);
    selectedNoteId = null;
    syncDraftFromNote(null);
    draftProjectId = projectFilter;
    isNewDraft = true;
    summaryResult = null;
    createdTaskIdsByIdx = {};
    notice = null;
    error = null;
    editorMode = 'edit';
  }

  async function handleSaveNote(e: SubmitEvent) {
    e.preventDefault();
    if (!canWrite) return;
    if ((!selectedNote && !isNewDraft) || busy || !draftTitle.trim()) return;
    const operationGeneration = scopeGeneration;
    notesMutation += 1;
    detailRequest++;
    busy = true;
    error = null;
    notice = null;
    try {
      const payload = {
        title: draftTitle.trim(),
        content: draftContent,
        tags: parseTagInput(draftTagsInput),
        projectId: draftProjectId || null,
        isPinned: draftIsPinned
      };
      const updated = selectedNote
        ? await updateNote(selectedNote.id, { ...payload, expectedUpdatedAt: selectedNote.updatedAt })
        : await createNote({ ...payload, workspaceId: workspace?.id });
      if (operationGeneration !== scopeGeneration) return;
      if (isNewDraft) notes = [updated, ...notes];
      isNewDraft = false;
      selectedNoteId = updated.id;
      const noteUrl = new URL(page.url.href);
      noteUrl.searchParams.set('noteId', updated.id);
      replaceState(noteUrl, page.state);
      notes = notes
        .map((n) => (n.id === updated.id ? updated : n))
        .sort(
          (a, b) => Number(b.isPinned) - Number(a.isPinned) || b.updatedAt.localeCompare(a.updatedAt)
        );
      syncDraftFromNote(updated);
      notice = t("Note saved.","Đã lưu ghi chú.");
    } catch (e) {
      if (operationGeneration !== scopeGeneration) return;
      error = e instanceof Error ? e.message : t("Failed to save note.","Không lưu được ghi chú.");
    } finally {
      if (operationGeneration === scopeGeneration) busy = false;
    }
  }

  async function handleDeleteNote() {
    if (!canWrite) return;
    if (!selectedNote) return;
    if (!window.confirm(t("Delete “", "Xóa “") + selectedNote.title + t("”? This cannot be undone.", "”? Không thể hoàn tác."))) return;
    const idToDelete = selectedNote.id;
    const operationGeneration = scopeGeneration;
    notesMutation += 1;
    detailRequest++;
    busy = true;
    error = null;
    notice = null;
    try {
      await deleteNote(idToDelete);
      if (operationGeneration !== scopeGeneration) return;
      notes = notes.filter((n) => n.id !== idToDelete);
      const next = notes[0] ?? null;
      selectedNoteId = null;
      summaryResult = null;
      createdTaskIdsByIdx = {};
      syncDraftFromNote(null);
      if (next) { const detail = await getNote(next.id); if (operationGeneration !== scopeGeneration) return; selectedNoteId = detail.id; syncDraftFromNote(detail); }
      const url = new URL(page.url.href);
      if (next) url.searchParams.set('noteId', next.id);
      else url.searchParams.delete('noteId');
      replaceState(url, page.state);
      notice = t("Note deleted.","Đã xóa ghi chú.");
    } catch (e) {
      if (operationGeneration !== scopeGeneration) return;
      error = e instanceof Error ? e.message : t("Failed to delete note.","Không xóa được ghi chú.");
    } finally {
      if (operationGeneration === scopeGeneration) busy = false;
    }
  }

  async function handleSummarizeNote() {
    if (!canWrite || isNewDraft) return;
    if (!selectedNote) return;
    const generation = scopeGeneration;
    const noteId = selectedNote.id;
    aiBusy = true;
    error = null;
    notice = null;
    createdTaskIdsByIdx = {};
    try {
      const result = await summarizeNote(noteId);
      if (generation !== scopeGeneration || selectedNoteId !== noteId) return;
      summaryResult = result;
      await workspaceSession.refreshQuota();
    } catch (e) {
      if (generation !== scopeGeneration) return;
      error = e instanceof Error ? e.message : t("Failed to summarize note with AI.","Không tóm tắt được ghi chú bằng AI.");
    } finally {
      if (generation === scopeGeneration) aiBusy = false;
    }
  }

  async function handleCreateTaskFromSuggestion(action: SuggestedActionItemDto, idx: number) {
    if (!canWrite || isNewDraft) return;
    if (!selectedNote || createdTaskIdsByIdx[idx]) return;
    const operationGeneration = scopeGeneration;
    notesMutation += 1;
    detailRequest++;
    busy = true;
    error = null;
    try {
      const created = await createTask({
        title: action.title,
        description: action.description ?? null,
        priority: action.priority,
        dueAt: action.suggestedDueDate ?? null,
        estimatedMinutes: action.estimatedMinutes ?? null,
        projectId: selectedNote.projectId ?? null,
        workspaceId: workspace?.id,
        sourceNoteId: selectedNote.id
      });
      if (operationGeneration !== scopeGeneration) return;
      createdTaskIdsByIdx = { ...createdTaskIdsByIdx, [idx]: created.id };
      notice = t(`Created task '${created.title}' from note action item.`, `Đã tạo công việc '${created.title}' từ ghi chú.`);
    } catch (e) {
      if (operationGeneration !== scopeGeneration) return;
      error = e instanceof Error ? e.message : t("Failed to create task from suggestion.","Không tạo được công việc từ đề xuất.");
    } finally {
      if (operationGeneration === scopeGeneration) busy = false;
    }
  }

  let canWrite = $derived(workspaceSession.canWriteActiveWorkspace);

  let loadedScope: string | null = null;
  onDestroy(() => { scopeGeneration += 1; });
  $effect(() => {
    const userId = workspaceSession.user?.id;
    const workspaceId = workspaceSession.activeWorkspaceId;
    const ready = !workspaceSession.loading;
    const key = userId && workspaceId ? JSON.stringify([userId, workspaceId]) : null;
    if (key && key === loadedScope) return;
    loadedScope = ready ? key : null;
    const generation = ++scopeGeneration;
    detailRequest++;
    searchRequest++;
    untrack(() => {
      const activeWorkspace = workspaceSession.activeWorkspace;
      workspace = null;
      projects = [];
      notes = [];
      selectedNoteId = null;
      isNewDraft = false;
      syncDraftFromNote(null);
      summaryResult = null;
      createdTaskIdsByIdx = {};
      revisions = [];
      selectedRevision = null;
      error = null;
      notice = null;
      busy = false;
      aiBusy = false;
      loading = ready && !!userId && !!activeWorkspace;
      if (ready && userId && workspaceId && activeWorkspace?.id === workspaceId) loadScope(userId, activeWorkspace, generation);
    });
  });

  onMount(() => {
    function protectNote(event: Event) {
      if (busy || !confirmDiscard()) event.preventDefault();
    }
    window.addEventListener('logonexus:before-workspace-change', protectNote);
    return () => window.removeEventListener('logonexus:before-workspace-change', protectNote);
  });

  beforeNavigate((navigation) => {
    if (hasUnsavedChanges) {
      if (navigation.willUnload) {
        navigation.cancel();
        return;
      }
      if (!confirmDiscard()) navigation.cancel();
      else navigationDiscardApproved = true;
    }
  });

  afterNavigate(() => {
    if (page.url.searchParams.get('new') === '1' && canWrite && !workspaceSession.loading && workspace?.id === workspaceSession.activeWorkspaceId && !loading) {
      handleCreateNote();
      return;
    }
    const requestedId = page.url.searchParams.get('noteId');
    if (requestedId) {
      const target = notes.find((n) => n.id === requestedId);
      if (target && selectedNoteId !== target.id) selectNote(target);
    }
  });
</script>

<div class="space-y-6">
  <div class="flex flex-wrap items-center gap-2 mb-4">
    {#if canWrite}
      <label class="text-sm">{t("New from template","Tạo từ mẫu")}<select aria-label={t("New from template","Tạo từ mẫu")} value="" onchange={(e) => { if(e.currentTarget.value) applyTemplate(e.currentTarget.value as keyof typeof templates); e.currentTarget.value = ''; }}>
          <option value="">{t("Choose a template","Chọn mẫu")}</option><option value="meeting">{t("Meeting minutes","Biên bản cuộc họp")}</option><option value="lesson">{t("Class notes","Ghi chú bài học")}</option><option value="week">{t("Weekly plan","Kế hoạch tuần")}</option>
        </select>
      </label>
    {/if}
    <button class="btn-secondary" disabled={!selectedNote && !isNewDraft} onclick={downloadMarkdown}>{t("Export Markdown","Xuất Markdown")}</button>
    <button class="btn-secondary" disabled={!selectedNote || isNewDraft} onclick={openHistory}>{t("Version history","Lịch sử phiên bản")}</button>
  </div>
  <div class="page-heading">
    <div>
      <h1 class="flex items-center gap-2"><FileText size={25} strokeWidth={1.7} />{t("Notes","Ghi chú")}</h1>
      <p class="text-xs text-slate-500">{t("Write in Markdown, pin notes and turn action items into tasks.","Viết Markdown, ghim ghi chú và tạo công việc từ nội dung.")}</p>
    </div>

    {#if workspaceSession.user}
      <div class="flex items-center gap-2 text-xs">
        <div
          class="inline-flex rounded-lg border border-slate-300 dark:border-slate-700 overflow-hidden"
        >
          <button
            type="button"
            onclick={() => (editorMode = 'edit')}
            class="px-3 py-1.5 font-medium {editorMode === 'edit'
              ? 'bg-blue-600 text-white'
              : 'bg-white dark:bg-slate-900'}"
          >{t("Edit","Chỉnh sửa")}</button>
          <button
            type="button"
            onclick={() => (editorMode = 'split')}
            class="px-3 py-1.5 font-medium {editorMode === 'split'
              ? 'bg-blue-600 text-white'
              : 'bg-white dark:bg-slate-900'}"
          >{t("Split","Chia đôi")}</button>
          <button
            type="button"
            onclick={() => (editorMode = 'preview')}
            class="px-3 py-1.5 font-medium {editorMode === 'preview'
              ? 'bg-blue-600 text-white'
              : 'bg-white dark:bg-slate-900'}"
          >{t("Preview","Xem trước")}</button>
        </div>
        <button
          type="button"
          onclick={handleCreateNote}
          disabled={!canWrite || busy}
          class="btn-primary inline-flex items-center gap-2"
        >
          <Plus size={16} />{t("New note","Tạo ghi chú")}</button>
      </div>
    {/if}
  </div>

  {#if !workspaceSession.loading && !workspaceSession.user}
    <div
      class="rounded-xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-8 text-center space-y-3"
    >
      <p class="text-sm text-slate-600 dark:text-slate-300">{t("Sign in with Google to create and organize Markdown notes in your workspace.","Đăng nhập để tạo và sắp xếp ghi chú trong không gian.")}</p>
      <a
        href={getLoginUrl('/notes')}
        class="inline-block px-4 py-2 rounded-lg bg-blue-600 hover:bg-blue-700 text-white text-xs font-semibold"
      >{t("Sign in with Google","Đăng nhập bằng Google")}</a>
    </div>
  {:else if workspaceSession.user}
    {#if error}
      <div
        class="p-3 rounded-lg bg-red-50 dark:bg-red-950/30 border border-red-200 dark:border-red-900 text-xs text-red-700 dark:text-red-400"
      >
        {error}
      </div>
    {/if}
    {#if notice}
      <div
        class="p-3 rounded-lg bg-emerald-50 dark:bg-emerald-950/30 border border-emerald-200 dark:border-emerald-900 text-xs text-emerald-700 dark:text-emerald-300"
      >
        {notice}
      </div>
    {/if}

    <div class="grid grid-cols-1 lg:grid-cols-[280px_minmax(0,1fr)] gap-5 items-start">
      <!-- Notes List Sidebar -->
      <aside
        class="min-w-0 rounded-xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 shadow-sm space-y-3 text-xs"
      >
        <div class="flex items-center justify-between">
          <h2 class="font-semibold text-slate-900 text-sm">{t("Your notes","Ghi chú của bạn")}</h2>
          <span class="text-slate-500">{filteredNotes.length}</span>
        </div>
        <input
          type="search"
          bind:value={searchQuery}
          placeholder={t("Search notes...","Tìm ghi chú...")}
          aria-label={t("Search notes", "Tìm ghi chú")}
          class="w-full px-3 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950"
        />

        <div class="flex items-center justify-between gap-2">
          <select
            bind:value={projectFilter}
            aria-label={t("Filter notes by project", "Lọc ghi chú theo dự án")}
            class="flex-1 min-w-0 px-2 py-1.5 rounded border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950"
          >
            <option value="">{t("All projects","Mọi dự án")}</option>
            {#each projects as proj (proj.id)}
              <option value={proj.id}>{proj.title}</option>
            {/each}
          </select>
          <label class="flex items-center gap-1 cursor-pointer shrink-0">
            <input type="checkbox" bind:checked={pinnedOnly} class="rounded border-slate-300" />{t("Pinned","Đã ghim")}</label>
        </div>

        {#if allTags.length > 0}
          <div class="flex flex-wrap gap-1">
            {#each allTags as tag (tag)}
              <button
                type="button"
                onclick={() => (activeTagFilter = activeTagFilter === tag ? null : tag)}
                class="px-2 py-0.5 rounded-full text-[10px] border {activeTagFilter === tag
                  ? 'border-blue-600 bg-blue-600 text-white'
                  : 'border-slate-200 dark:border-slate-700 text-slate-600 dark:text-slate-300'}"
              >
                #{tag}
              </button>
            {/each}
          </div>
        {/if}

        {#if loading}
          <p class="text-slate-400">{t("Loading notes…","Đang tải ghi chú…")}</p>
        {:else}
          <div class="space-y-1.5 max-h-[540px] overflow-y-auto pr-1">
            {#each filteredNotes as note (note.id)}
              <button
                type="button"
                onclick={async () => {
                  if (!await selectNote(note)) return;
                  const noteUrl = new URL(page.url.href);
                  noteUrl.searchParams.set('noteId', note.id);
                  replaceState(noteUrl, page.state);
                }}
                class="w-full text-left p-2.5 rounded-lg border transition-colors space-y-1 {selectedNoteId ===
                note.id
                  ? 'border-blue-500 bg-blue-50/40 dark:bg-blue-950/20'
                  : 'border-slate-100 dark:border-slate-800 hover:bg-slate-50 dark:hover:bg-slate-800/40'}"
              >
                <div class="flex items-center justify-between gap-1">
                  <span class="font-semibold truncate text-slate-900 dark:text-slate-100">
                    {note.title}
                  </span>
                  {#if note.isPinned}
                    <span
                      class="text-[10px] px-1.5 py-0.5 rounded bg-amber-100 dark:bg-amber-950/60 text-amber-700 dark:text-amber-300 shrink-0"
                    >{t("Pinned","Đã ghim")}</span>
                  {/if}
                </div>
                <div class="text-[10px] text-slate-400">
                  {note.projectTitle ? `${note.projectTitle} · ` : ''}{note.updatedAt.slice(0, 10)}
                </div>
              </button>
            {:else}
              <p class="text-slate-400 italic py-4 text-center">{t("No notes match filters.","Không có ghi chú phù hợp bộ lọc.")}</p>
            {/each}
          </div>
        {/if}
      </aside>

      <!-- Editor & Preview -->
      <section
        class="min-w-0 rounded-xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-5 shadow-sm"
      >
        {#if !selectedNote && !isNewDraft}
          <div class="py-16 text-center space-y-3">
            <p class="text-sm text-slate-500">{t("Select a note or create a new Markdown note.","Chọn ghi chú hoặc tạo ghi chú mới.")}</p>
            <button
              type="button"
              onclick={handleCreateNote}
              disabled={!canWrite || busy}
              class="px-4 py-2 rounded-lg bg-blue-600 hover:bg-blue-700 text-white text-xs font-semibold"
            >{t("Create First Note","Tạo ghi chú đầu tiên")}</button>
          </div>
        {:else}
          <form onsubmit={handleSaveNote} class="space-y-4 text-sm">
            <div
              class="flex flex-wrap items-center justify-between gap-2 text-xs text-slate-500"
              aria-live="polite"
            >
              <span>{hasUnsavedChanges ? t("Unsaved changes","Thay đổi chưa lưu") : t("All changes saved","Đã lưu mọi thay đổi")}</span><span
                >{canWrite ? t("Markdown supported","Hỗ trợ Markdown") : t("Read-only access","Quyền chỉ xem")}</span
              >
            </div>
            <div class="flex flex-wrap items-center gap-2.5">
              <input
                type="text"
                bind:value={draftTitle}
                readonly={!canWrite}
                placeholder={t("Note title","Tiêu đề ghi chú")}
                maxlength={300}
                required
                aria-label={t("Note title","Tiêu đề ghi chú")}
                class="flex-1 min-w-0 w-full sm:w-auto px-3 py-2 text-sm font-semibold rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950"
              />
              <label
                class="flex items-center gap-1.5 px-2.5 py-2 rounded-lg border border-slate-300 dark:border-slate-700 cursor-pointer"
              >
                <input
                  type="checkbox"
                  bind:checked={draftIsPinned}
                  disabled={!canWrite}
                  class="rounded border-slate-300"
                />{t("Pin","Ghim")}</label>
              <button
                type="submit"
                disabled={!canWrite || busy || !draftTitle.trim()}
                class="px-4 py-2 rounded-lg bg-blue-600 hover:bg-blue-700 text-white font-semibold disabled:opacity-50"
              >
                {busy ? t("Saving…","Đang lưu…") : t("Save Note","Lưu ghi chú")}
              </button>
              <button
                type="button"
                onclick={handleSummarizeNote}
                disabled={!canWrite || isNewDraft || busy || aiBusy}
                class="px-3.5 py-2 rounded-lg bg-indigo-600 hover:bg-indigo-700 text-white font-semibold disabled:opacity-50"
              >
                {aiBusy ? t("Summarizing…","Đang tóm tắt…") : t("Summarize saved note","Tóm tắt ghi chú đã lưu")}
              </button>
              <button
                type="button"
                onclick={handleDeleteNote}
                disabled={!canWrite || isNewDraft || busy || aiBusy}
                class="px-3 py-2 rounded-lg border border-red-300 dark:border-red-900 text-red-600 hover:bg-red-50 dark:hover:bg-red-950/30"
              >{t("Delete","Xóa")}</button>
            </div>

            <div class="grid grid-cols-1 sm:grid-cols-2 gap-2.5">
              <div>
                <label for="note-project" class="block font-medium text-slate-500 mb-1">{t("Project","Dự án")}</label>
                <select
                  id="note-project"
                  bind:value={draftProjectId}
                  disabled={!canWrite}
                  class="w-full px-2.5 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950"
                >
                  <option value="">{t("No project","Không có dự án")}</option>
                  {#if draftProjectId && !projects.some(project => project.id === draftProjectId)}
                    <option value={draftProjectId}>{t('Loading project…', 'Đang tải dự án…')}</option>
                  {/if}
                  {#each projects as proj (proj.id)}
                    <option value={proj.id}>{proj.title}</option>
                  {/each}
                </select>
              </div>
              <div>
                <label for="note-tags" class="block font-medium text-slate-500 mb-1"
                  >{t("Tags (comma-separated)","Nhãn (cách nhau bằng dấu phẩy)")}</label
                >
                <input
                  id="note-tags"
                  type="text"
                  bind:value={draftTagsInput}
                  readonly={!canWrite}
                  placeholder={t("architecture, meeting-notes","kiến trúc, biên bản họp")}
                  class="w-full px-2.5 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950"
                />
              </div>
            </div>

            {#if summaryResult}
              <div
                class="rounded-xl border border-indigo-200 dark:border-indigo-900 bg-indigo-50/60 dark:bg-indigo-950/25 p-4 space-y-3"
              >
                <div class="flex items-center justify-between gap-2">
                  <div class="font-semibold text-indigo-900 dark:text-indigo-200">{t("AI Summary &amp; Suggested Action Items","Tóm tắt AI và công việc được đề xuất")}</div>
                  <div class="flex items-center gap-2">
                    <span class="font-mono text-[10px] text-indigo-600 dark:text-indigo-400">
                      {summaryResult.usage.modelUsed} · {summaryResult.usage.totalTokens} {t("tokens", "token")}
                    </span>
                    <button
                      type="button"
                      onclick={() => (summaryResult = null)}
                      class="px-2 py-0.5 rounded border border-indigo-200 dark:border-indigo-800 text-[10px]"
                    >{t("Dismiss","Đóng")}</button>
                  </div>
                </div>

                <p class="text-slate-800 dark:text-slate-200 leading-relaxed">{summaryResult.summary}</p>

                {#if summaryResult.keyPoints.length > 0}
                  <ul class="list-disc pl-5 space-y-0.5 text-slate-700 dark:text-slate-300">
                    {#each summaryResult.keyPoints as point, pIdx (pIdx)}
                      <li>{point}</li>
                    {/each}
                  </ul>
                {/if}

                {#if summaryResult.suggestedActionItems.length > 0}
                  <div class="space-y-1.5 pt-2 border-t border-indigo-200/70 dark:border-indigo-900">
                    <div
                      class="font-semibold text-[11px] uppercase tracking-wide text-indigo-700 dark:text-indigo-300"
                    >
                      {t("Suggested Action Items", "Công việc được đề xuất")} ({summaryResult.suggestedActionItems.length})
                    </div>
                    {#each summaryResult.suggestedActionItems as action, aIdx (`${aIdx}:${action.title}`)}
                      {@const createdTaskId = createdTaskIdsByIdx[aIdx]}
                      <div
                        class="flex flex-wrap items-center justify-between gap-2 p-2 rounded-lg bg-white/80 dark:bg-slate-900/70 border border-indigo-100 dark:border-indigo-900"
                      >
                        <div class="space-y-0.5 min-w-0 flex-1">
                          <div class="font-semibold text-slate-900 dark:text-slate-100">
                            {action.title}
                          </div>
                          <div class="text-[11px] text-slate-500">
                            {t("Priority","Ưu tiên")}: {enumLabel(action.priority)}
                            {action.estimatedMinutes ? ` · ${action.estimatedMinutes}m` : ''}
                            {action.suggestedDueDate
                              ? ` · ${t("Due", "Hạn")} ${action.suggestedDueDate.slice(0, 10)}`
                              : ''}
                          </div>
                        </div>
                        {#if createdTaskId}
                          <a
                            href={`/tasks?taskId=${encodeURIComponent(createdTaskId)}`}
                            class="px-2.5 py-1 rounded bg-emerald-100 dark:bg-emerald-950/60 text-emerald-700 dark:text-emerald-300 font-semibold text-[11px]"
                          >
                            {t("Created · View Task →", "Đã tạo · Xem công việc →")}
                          </a>
                        {:else}
                          <button
                            type="button"
                            onclick={() => handleCreateTaskFromSuggestion(action, aIdx)}
                            disabled={!canWrite || busy}
                            class="px-2.5 py-1 rounded bg-indigo-600 hover:bg-indigo-700 text-white font-medium text-[11px] disabled:opacity-50"
                          >
                            {t("+ Create Task", "+ Tạo công việc")}
                          </button>
                        {/if}
                      </div>
                    {/each}
                  </div>
                {/if}
              </div>
            {/if}

            <div class="grid grid-cols-1 {editorMode === 'split' ? 'md:grid-cols-2' : ''} gap-4">
              {#if editorMode !== 'preview'}
                <div class="space-y-1">
                  <label for="note-markdown-body" class="block font-medium text-slate-500"
                    >Markdown</label
                  >
                  <textarea
                    id="note-markdown-body"
                    rows={22}
                    readonly={!canWrite}
                    bind:value={draftContent}
                    class="w-full p-3 font-mono text-xs rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950 leading-relaxed"
                  ></textarea>
                </div>
              {/if}

              {#if editorMode !== 'edit'}
                <div class="space-y-1">
                  <div class="font-medium text-slate-500">{t("Preview","Xem trước")}</div>
                  <div
                    class="min-h-[340px] max-h-[420px] overflow-y-auto p-4 rounded-lg border border-slate-200 dark:border-slate-800 bg-slate-50/70 dark:bg-slate-950 text-sm text-slate-800 dark:text-slate-200 space-y-2"
                  >
                    {#snippet renderInlines(tokens: MarkdownInlineToken[])}
                      {#each tokens as tok, i (i)}
                        {#if tok.type === 'bold'}
                          <strong>{tok.text}</strong>
                        {:else if tok.type === 'italic'}
                          <em>{tok.text}</em>
                        {:else if tok.type === 'code'}
                          <code
                            class="px-1 py-0.5 rounded bg-slate-100 dark:bg-slate-800 font-mono text-[12px]"
                            >{tok.text}</code
                          >
                        {:else if tok.type === 'link'}
                          <a
                            href={tok.href}
                            target="_blank"
                            rel="noopener noreferrer"
                            class="text-blue-600 dark:text-blue-400 underline">{tok.text}</a
                          >
                        {:else}
                          {tok.text}
                        {/if}
                      {/each}
                    {/snippet}

                    {#if previewBlocks.length === 0}
                      <p class="text-slate-400 italic">{t("Nothing to preview yet.","Chưa có nội dung xem trước.")}</p>
                    {:else}
                      {#each previewBlocks as block, bIdx (bIdx)}
                        {#if block.type === 'heading'}
                          {#if block.level === 1}
                            <h1 class="text-lg font-bold pt-1">
                              {@render renderInlines(block.inlines)}
                            </h1>
                          {:else if block.level === 2}
                            <h2 class="text-base font-semibold pt-1">
                              {@render renderInlines(block.inlines)}
                            </h2>
                          {:else}
                            <h3 class="text-sm font-semibold pt-0.5">
                              {@render renderInlines(block.inlines)}
                            </h3>
                          {/if}
                        {:else if block.type === 'blockquote'}
                          <blockquote
                            class="border-l-2 border-blue-400 pl-3 italic text-slate-600 dark:text-slate-300"
                          >
                            {@render renderInlines(block.inlines)}
                          </blockquote>
                        {:else if block.type === 'code'}
                          <pre
                            class="p-3 rounded-lg bg-slate-900 text-slate-100 overflow-x-auto text-xs font-mono"><code
                              >{block.text}</code
                            ></pre>
                        {:else if block.type === 'hr'}
                          <hr class="my-2 border-slate-200 dark:border-slate-700" />
                        {:else if block.type === 'list'}
                          {#if block.ordered}
                            <ol class="list-decimal pl-5 space-y-1">
                              {#each block.items as itemTokens, lIdx (lIdx)}
                                <li>{@render renderInlines(itemTokens)}</li>
                              {/each}
                            </ol>
                          {:else}
                            <ul class="list-disc pl-5 space-y-1">
                              {#each block.items as itemTokens, lIdx (lIdx)}
                                <li>{@render renderInlines(itemTokens)}</li>
                              {/each}
                            </ul>
                          {/if}
                        {:else}
                          <p class="leading-relaxed">{@render renderInlines(block.inlines)}</p>
                        {/if}
                      {/each}
                    {/if}
                  </div>
                </div>
              {/if}
            </div>
          </form>
        {/if}
      </section>
    </div>
  {/if}
</div>

<dialog bind:this={historyDialog} aria-label={t("Note version history", "Lịch sử phiên bản ghi chú")} class="w-[900px] max-w-[90vw]">
  <div class="flex justify-between items-center mb-4"><h2 class="text-lg font-semibold">{t("Version history","Lịch sử phiên bản")}</h2><button class="btn-secondary" onclick={() => historyDialog.close()}>{t("Close","Đóng")}</button></div>
  <p class="text-sm mb-4">{t("Previous versions, newest first. Restoring creates another history entry.","Phiên bản trước theo thứ tự mới nhất. Khôi phục sẽ lưu thêm một phiên bản lịch sử.")}</p>
  <div class="grid grid-cols-[240px_1fr] gap-4">
    <div class="max-h-96 overflow-auto">
      {#each revisions as revision (revision.id)}
        <button class="block w-full text-left p-3 border-b" aria-pressed={selectedRevision?.id === revision.id} onclick={() => selectedRevision = revision}>
          <strong>{revision.title}</strong><br/><small>{new Date(revision.savedAt).toLocaleString(dateLocale())}</small>
        </button>
      {:else}<p>{t("No previous versions yet.","Chưa có phiên bản trước.")}</p>{/each}
    </div>
    <div>{#if selectedRevision}<h3 class="font-semibold">{selectedRevision.title}</h3>
      <pre class="whitespace-pre-wrap break-words max-h-80 overflow-auto my-4">{selectedRevision.content}</pre>
      {#if canWrite}<button class="btn-primary" disabled={busy} onclick={restoreVersion}>{t("Restore this version","Khôi phục phiên bản này")}</button>{/if}
    {:else}<p>{t("Select a version to inspect it before restoring.","Chọn phiên bản để xem trước khi khôi phục.")}</p>{/if}</div>
  </div>
</dialog>