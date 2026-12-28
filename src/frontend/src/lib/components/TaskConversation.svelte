<script lang="ts">
  import { t, dateLocale, enumLabel } from '#lib/i18n.svelte.js';
  import { apiFetch, apiMutate } from '#lib/api/http.js';
  import type { WorkspaceMemberDto } from '#lib/api/types.js';
  let {
    taskId,
    onRepeated,
    members = [],
    readOnly = false
  }: {
    onRepeated?: () => Promise<void>;
    taskId: string;
    members?: WorkspaceMemberDto[];
    readOnly?: boolean;
  } = $props();
  type Comment = { id: string; authorName: string; body: string; createdAt: string };
  let comments = $state<Comment[]>([]);
  let body = $state('');
  let mentions = $state<string[]>([]);
  let error = $state('');
  let busy = $state(false);
  let repeats = $state(4);
  let notice = $state('');
  $effect(() => {
    const id = taskId;
    let current = true;
    comments = [];
    body = '';
    mentions = [];
    notice = '';
    error = '';
    apiFetch<Comment[]>('/tasks/' + id + '/comments')
      .then((x) => {
        if (current) comments = x;
      })
      .catch(() => {
        if (current) error = t("Could not load comments.","Không tải được bình luận.");
      });
    return () => {
      current = false;
    };
  });
  async function send(event: SubmitEvent) {
    event.preventDefault();
    if (readOnly || busy || !body.trim()) return;
    busy = true;
    error = '';
    try {
      const item = await apiMutate<Comment>('/tasks/' + taskId + '/comments', 'POST', {
        jsonBody: { body, mentionUserIds: mentions }
      });
      comments = [item, ...comments];
      body = '';
      mentions = [];
    } catch {
      error = t("Comment could not be posted.","Không gửi được bình luận.");
    } finally {
      busy = false;
    }
  }
  async function repeat() {
    if (readOnly || busy || !confirm(t("Create ","Tạo ") + repeats + t(" future weekly copies of this task?"," bản sao hằng tuần của công việc này?")))
      return;
    busy = true;
    error = '';
    try {
      await apiMutate('/tasks/' + taskId + '/repeat', 'POST', { jsonBody: { count: repeats } });
      notice = t("Weekly copies created.","Đã tạo công việc hằng tuần.");
      await onRepeated?.();
    } catch {
      error = t("Could not repeat task. Set a due date and choose 1–52 copies.","Không lặp được công việc. Đặt hạn và chọn 1–52 bản sao.");
    } finally {
      busy = false;
    }
  }
</script>

<section class="border-t border-slate-200 pt-5 space-y-4">
  <h3 class="font-semibold">{t("Comments &amp; mentions","Bình luận và nhắc thành viên")}</h3>
  {#if error}<p role="alert" class="text-red-600">{error}</p>{/if}
  {#if notice}<p role="status">{notice}</p>{/if}
  {#if !readOnly}
    <form onsubmit={send} class="space-y-2">
      <label class="block"
        >{t("Comment","Bình luận")}<textarea aria-label={t("Comment","Bình luận")} maxlength="4000" required class="w-full" bind:value={body}
        ></textarea></label
      >
      <fieldset>
        <legend class="text-xs text-slate-500">{t("Notify members with an @mention","Nhắc thành viên bằng @")}</legend>
        <div class="flex flex-wrap gap-3">
          {#each members as member (member.userId)}
            <label class="flex items-center gap-1"
              ><input
                type="checkbox"
                bind:group={mentions}
                value={member.userId}
              />@{member.displayName}</label
            >
          {/each}
        </div>
      </fieldset>
      <button class="btn-primary" disabled={busy || !body.trim()}>{t("Post comment","Gửi bình luận")}</button>
    </form>
  {/if}
  <div class="space-y-3 max-h-72 overflow-auto">
    {#each comments as c (c.id)}
      <article class="border border-slate-200 rounded-lg p-3">
        <strong>{c.authorName}</strong><time class="ml-3 text-xs text-slate-500"
          >{new Date(c.createdAt).toLocaleString(dateLocale())}</time
        >
        <p class="whitespace-pre-wrap break-words mt-2">{c.body}</p>
      </article>
    {:else}<p class="text-slate-500">{t("No comments yet.","Chưa có bình luận.")}</p>{/each}
  </div>
  {#if !readOnly}
    <details class="border-t border-slate-200 pt-4">
      <summary>{t("Repeat weekly","Lặp hằng tuần")}</summary>
      <p class="text-xs text-slate-500 my-2">{t("Create future copies using this task’s due date. Copies start with unchecked checklists.","Tạo bản sao tương lai từ hạn công việc. Danh sách kiểm tra của bản sao chưa được đánh dấu.")}</p>
      <label
        >{t("Number of future weeks","Số tuần tương lai")}<input
          type="number"
          min="1"
          max="52"
          step="1"
          bind:value={repeats}
          class="w-24"
        /></label
      >
      <button
        class="btn-secondary"
        disabled={busy || !Number.isInteger(repeats) || repeats < 1 || repeats > 52}
        onclick={repeat}>{t("Create weekly tasks","Tạo công việc hằng tuần")}</button
      >
    </details>
  {/if}
</section>
