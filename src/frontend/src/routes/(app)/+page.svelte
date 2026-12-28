<script lang="ts">
  import { t, dateLocale, enumLabel } from '#lib/i18n.svelte.js';
  import { resolve } from '$app/paths';
  import { goto } from '$app/navigation';
  import ArrowUpRight from '@lucide/svelte/icons/arrow-up-right';
  import Check from '@lucide/svelte/icons/check';
  import ChevronLeft from '@lucide/svelte/icons/chevron-left';
  import ChevronRight from '@lucide/svelte/icons/chevron-right';
  import Plus from '@lucide/svelte/icons/plus';
  import CalendarDays from '@lucide/svelte/icons/calendar-days';
  import CalendarPlus from '@lucide/svelte/icons/calendar-plus';
  import ListChecks from '@lucide/svelte/icons/list-checks';
  import Clock3 from '@lucide/svelte/icons/clock-3';
  import Flag from '@lucide/svelte/icons/flag';
  import NotebookPen from '@lucide/svelte/icons/notebook-pen';
  import Files from '@lucide/svelte/icons/files';
  import FileText from '@lucide/svelte/icons/file-text';
  import StickyNote from '@lucide/svelte/icons/sticky-note';
  import Pin from '@lucide/svelte/icons/pin';
  import Sparkles from '@lucide/svelte/icons/sparkles';
  import X from '@lucide/svelte/icons/x';
  import ArrowRight from '@lucide/svelte/icons/arrow-right';
  import AiPlannerModal from '#lib/components/AiPlannerModal.svelte';
  import { getAgenda } from '#lib/api/calendarApi.js';
  import { listNoteSummaries } from '#lib/api/notesApi.js';
  import { listDocuments } from '#lib/api/documentsApi.js';
  import { listTaskSummaries, updateTask } from '#lib/api/tasksApi.js';
  import type { TaskItemDto } from '#lib/api/types.js';
  import { workspaceSession as session } from '#lib/stores/session.svelte.js';

  type Work = Pick<
    TaskItemDto,
    | 'id'
    | 'title'
    | 'status'
    | 'priority'
    | 'projectTitle'
    | 'projectColor'
    | 'dueAt'
    | 'scheduledStartAt'
  >;
  type Appointment = {
    id: string;
    title: string;
    startAt: string;
    endAt: string;
    allDay: boolean;
    description?: string | null;
  };
  type Entry = { id: string; title: string; detail: string; pinned?: boolean };
  type Tab = 'Today' | 'Upcoming' | 'Completed';
  const tabs: Tab[] = ['Today','Upcoming','Completed'];
  let tab = $state<Tab>('Today');
  let today = $state(new Date());
  let selected = $state(new Date());
  let canEdit = $derived(session.canWriteActiveWorkspace);
  let first = $derived(addDays(selected, -((selected.getDay() + 6) % 7)));
  let monday = $derived(first.getTime());
  let week = $derived(Array.from({ length: 7 }, (_, i) => addDays(first, i)));
  let savedTasks = $state<import('#lib/api/tasksApi.js').TaskSummaryDto[]>([]);
  let events = $state<Appointment[]>([]);
  let notes = $state<Entry[]>([]);
  let files = $state<Entry[]>([]);
  let busy = $state(false);
  let loadingWeek = $state(false);
  let overviewError = $state('');
  let weekError = $state('');
  let updateError = $state('');
  let pending = $state<string[]>([]);
  let reload = $state(0);
  let showPlanner = $state(false);
  let dialog: HTMLDialogElement;
  let entry = $state({ title: '', detail: '' });
  let all = $state(false);
  let tasks = $derived(savedTasks);
  let endOfDay = $derived(addDays(today, 1).getTime());
  let greeting = $derived(
    today.getHours() < 12 ? t("Good morning","Chào buổi sáng") : today.getHours() < 18 ? t("Good afternoon","Chào buổi chiều") : t("Good evening","Chào buổi tối")
  );
  let firstName = $derived(session.user?.displayName?.trim().split(/\s+/)[0]);
  const open = (t: Work) => t.status === 'Todo' || t.status === 'InProgress';
  const due = (t: Work) =>
    t.scheduledStartAt && (!t.dueAt || Date.parse(t.scheduledStartAt) < Date.parse(t.dueAt))
      ? t.scheduledStartAt
      : t.dueAt;
  const dueTime = (t: Work) => Date.parse(due(t) ?? '') || Infinity;
  const urgent = (t: Work) => ['Urgent', 'High'].includes(t.priority);
  let focus = $derived(
    tasks.filter((t) => open(t) && dueTime(t) < endOfDay).sort((a, b) => dueTime(a) - dueTime(b))
  );
  let upcoming = $derived(
    tasks
      .filter((t) => open(t) && dueTime(t) >= endOfDay)
      .sort((a, b) => Number(urgent(b)) - Number(urgent(a)) || dueTime(a) - dueTime(b))
  );
  let completed = $derived(tasks.filter((t) => t.status === 'Done'));
  let visible = $derived(tab === 'Today' ? focus : tab === 'Upcoming' ? upcoming : completed);
  let todayEvents = $derived(onDate(events, selected));
  const shortDate = (d: Date) => d.toLocaleDateString(dateLocale(), { month: 'short', day: 'numeric' });
  const time = (iso: string) =>
    new Date(iso).toLocaleTimeString(dateLocale(), { hour: 'numeric', minute: '2-digit' });
  function addDays(d: Date, offset: number) {
    return new Date(d.getFullYear(), d.getMonth(), d.getDate() + offset);
  }
  function ymd(d: Date) {
    return [
      d.getFullYear(),
      String(d.getMonth() + 1).padStart(2, '0'),
      String(d.getDate()).padStart(2, '0')
    ].join('-');
  }
  function onDate(items: Appointment[], d: Date) {
    return items
      .filter(
        (e) =>
          Date.parse(e.startAt) < addDays(d, 1).getTime() &&
          Date.parse(e.endAt) > addDays(d, 0).getTime()
      )
      .sort((a, b) => Date.parse(a.startAt) - Date.parse(b.startAt));
  }
  function chooseTab(next: Tab) {
    tab = next;
    all = false;
  }
  function inspect(name: string, detail: string) {
    entry = { title: name, detail };
    dialog.showModal();
  }
  $effect(() => {
    const timer = setInterval(() => {
      const now = new Date();
      if (ymd(now) !== ymd(today) && ymd(selected) === ymd(today)) selected = now;
      if (today.getHours() !== now.getHours() || ymd(now) !== ymd(today)) today = now;
    }, 60000);
    return () => clearInterval(timer);
  });
  $effect(() => {
    const ws = session.activeWorkspaceId;
    void reload;
    savedTasks = [];
    notes = [];
    files = [];
    overviewError = '';
    updateError = '';
    showPlanner = false;
    if (!ws) {
      overviewError = t("No workspace available. Check your workspace in Settings.","Chưa có không gian. Hãy kiểm tra trong Cài đặt.");
      return;
    }
    let valid = true;
    busy = true;
    Promise.allSettled([
      listTaskSummaries(ws),
      listNoteSummaries(ws, 4),
      listDocuments(ws)
    ]).then(([ts, ns, ds]) => {
      if (!valid) return;
      const failed = [];
      if (ts.status === 'fulfilled') savedTasks = ts.value;
      else failed.push('tasks');
      if (ns.status === 'fulfilled')
        notes = [...ns.value]
          .sort(
            (a, b) =>
              Number(b.isPinned) - Number(a.isPinned) ||
              Date.parse(b.updatedAt) - Date.parse(a.updatedAt)
          )
          .slice(0, 4)
          .map((n) => ({
            id: n.id,
            title: n.title,
            detail: shortDate(new Date(n.updatedAt)),
            pinned: n.isPinned
          }));
      else failed.push('notes');
      if (ds.status === 'fulfilled')
        files = ds.value
          .sort((a, b) => Date.parse(b.updatedAt) - Date.parse(a.updatedAt))
          .slice(0, 4)
          .map((d) => ({ id: d.id, title: d.title, detail: shortDate(new Date(d.updatedAt)) }));
      else failed.push('documents');
      if (failed.length) overviewError = t('Could not load ', 'Không thể tải ') + failed.map((name) => ({ tasks: t('tasks', 'công việc'), projects: t('projects', 'dự án'), notes: t('notes', 'ghi chú'), documents: t('documents', 'tài liệu') }[name] ?? name)).join(', ') + '.';
      busy = false;
    });
    return () => {
      valid = false;
    };
  });
  $effect(() => {
    const ws = session.activeWorkspaceId;
    const start = new Date(monday);
    void reload;
    if (!session.user || !ws) return;
    let valid = true;
    events = [];
    loadingWeek = true;
    weekError = '';
    getAgenda({ workspaceId: ws, from: start.toISOString(), to: addDays(start, 7).toISOString() })
      .then((res) => {
        if (valid) events = res.events;
      })
      .catch(() => {
        if (valid) weekError = t("Could not load this week.","Không tải được lịch tuần này.");
      })
      .finally(() => {
        if (valid) loadingWeek = false;
      });
    return () => {
      valid = false;
    };
  });
  async function toggle(work: Work) {
    if (!canEdit || pending.includes(work.id)) return;
    const status = work.status === 'Done' ? 'Todo' : 'Done';
    const ws = session.activeWorkspaceId;
    pending = [...pending, work.id];
    updateError = '';
    try {
      const updated = await updateTask(work.id, { status });
      if (ws === session.activeWorkspaceId)
        savedTasks = savedTasks.map((x) => (x.id === updated.id ? updated : x));
    } catch {
      if (ws === session.activeWorkspaceId) updateError = t("Task could not be updated. Please try again.","Không cập nhật được công việc. Vui lòng thử lại.");
    } finally {
      pending = pending.filter((id) => id !== work.id);
    }
  }
  async function edit(task?: Work) {
    await goto(resolve('/(app)/tasks') + (task ? '?taskId=' + encodeURIComponent(task.id) : '?new=1'));
  }
</script>

<section class="welcome">
  <div class="date">
    <CalendarDays size={15} />{today.toLocaleDateString(dateLocale(), {
      weekday: 'long',
      month: 'long',
      day: 'numeric'
    })}
  </div>
  <h1>{greeting}{firstName ? ', ' + firstName : ''}</h1>
  <p>
    {#if busy}{t("Loading your day…", "Đang tải lịch trong ngày…")}{:else if overviewError}{t("Check your workspace below.", "Xem không gian làm việc bên dưới.")}{:else if focus.length}{t("You have", "Bạn có")} <strong>{focus.length} {t(focus.length === 1 ? "task" : "tasks", "công việc")}</strong> {t("to focus on today.", "cần tập trung hôm nay.")}{:else}{t("You’re all caught up for today.", "Bạn đã hoàn thành mọi việc hôm nay.")}{/if}
  </p>
  <div class="actions">
    {#if canEdit}<button class="btn-primary" onclick={() => edit()}><Plus size={17} />{t("New task","Tạo công việc")}</button
      >{/if}
    {#if session.user && canEdit && session.user?.isAiAccessEnabled}
      <button
        class="btn-secondary"
        disabled={busy || !savedTasks.some(open)}
        onclick={() => (showPlanner = true)}><Sparkles size={16} />{t("Plan my day","Lập lịch hôm nay")}</button
      >
    {:else}
      <a class="btn-secondary" href="#schedule" onclick={() => (selected = new Date())}
        ><CalendarDays size={16} />{t("View schedule","Xem lịch")}</a
      >
    {/if}
  </div>
</section>
{#if overviewError || weekError}
  <div class="notice" role="alert">
    {overviewError}
    {weekError} <button class="underline" onclick={() => reload++}>{t("Retry","Thử lại")}</button>
  </div>
{/if}
<div class="overview-grid">
  <section class="surface panel todo">
    <div class="panel-head">
      <h2><ListChecks size={20} />{t("Workspace tasks","Công việc trong không gian")}</h2>
      <a href={resolve('/(app)/tasks')} class="see">{t("View all","Xem tất cả")}<ArrowUpRight size={15} /></a>
    </div>
    <div class="filters">
      {#each tabs as label (label)}
        <button aria-pressed={tab === label} onclick={() => chooseTab(label)}
          >{label === "Today" ? t("Today","Hôm nay") : label === "Upcoming" ? t("Upcoming","Sắp tới") : t("Completed","Đã hoàn thành")}{#if label === "Today"}<span>{focus.length}</span>{/if}</button
        >
      {/each}
    </div>
    {#if updateError}<p class="notice" role="alert">{updateError}</p>{/if}
    {#if busy}<p class="empty-state">{t("Loading tasks…","Đang tải công việc…")}</p>
    {:else}
      {#each visible.slice(0, all ? visible.length : 5) as t (t.id)}
        {@const when = due(t)}
        {@const done = t.status === 'Done'}
        <div class="task" class:done>
          <button
            class="check"
            role="checkbox"
            aria-checked={done}
            aria-label={t.title}
            disabled={!canEdit || pending.includes(t.id)}
            onclick={() => toggle(t)}
            ><span
              >{#if done}<Check size={13} />{/if}</span
            ></button
          >
          <button class="task-name" onclick={() => edit(t)}>
            <strong>{t.title}</strong>
            <span class="meta">
              {#if t.projectTitle}<i style:background-color={t.projectColor || '#419d89'}></i><span
                  >{t.projectTitle}</span
                >{/if}
              {#if when}<span class="due" class:late={!done && dueTime(t) < addDays(today, 0).getTime()}
                  ><Clock3 size={12} />{ymd(new Date(when)) === ymd(today)
                    ? time(when)
                    : shortDate(new Date(when))}</span
                >{/if}
            </span>
          </button>
          <span class={'priority ' + t.priority} title={enumLabel(t.priority)}
            ><Flag size={14} /><span>{enumLabel(t.priority)}</span></span
          >
        </div>
      {:else}
        <div class="empty-state">
          <ListChecks size={26} />{tab === 'Today'
            ? t("Nothing due today.","Hôm nay không có công việc đến hạn.")
            : tab === 'Upcoming'
              ? t("No remaining tasks.","Không còn công việc nào.")
              : t("Completed tasks will appear here.","Công việc đã hoàn thành sẽ hiện ở đây.")}
          {#if tab === 'Today' && upcoming.length}<button
              class="see"
              onclick={() => chooseTab('Upcoming')}>{t("See upcoming tasks","Xem công việc sắp tới")}<ArrowRight size={14} /></button
            >{/if}
        </div>
      {/each}
      {#if visible.length > 5}<button class="see mt-3" onclick={() => (all = !all)}
          >{all ? t("Show fewer","Thu gọn") : t('Show all ' + visible.length + ' tasks', 'Xem tất cả ' + visible.length + ' công việc')}</button
        >{/if}
    {/if}
  </section>
  <section class="surface panel calendar" id="schedule">
    <div class="panel-head">
      <h2><CalendarDays size={19} />{t("Schedule","Lịch trình")}</h2>
      {#if session.user && canEdit}<a
          class="icon-btn"
          aria-label={t("New event", "Sự kiện mới")}
          href={resolve('/(app)/calendar') + '?new=1'}><CalendarPlus size={18} /></a
        >
      {:else}<button class="see today" onclick={() => (selected = new Date())}>{t("Today","Hôm nay")}</button>{/if}
    </div>
    <div class="month">
      <strong>{selected.toLocaleDateString(dateLocale(), { month: 'long', year: 'numeric' })}</strong>
      <button
        aria-label={t("Previous week", "Tuần trước")}
        class="icon-btn"
        onclick={() => (selected = addDays(selected, -7))}><ChevronLeft size={16} /></button
      >
      <button aria-label={t("Next week", "Tuần sau")} class="icon-btn" onclick={() => (selected = addDays(selected, 7))}
        ><ChevronRight size={16} /></button
      >
    </div>
    <div class="week">
      {#each week as d (ymd(d))}
        <button
          aria-label={d.toDateString()}
          aria-pressed={ymd(d) === ymd(selected)}
          class:has-event={onDate(events, d).length > 0}
          onclick={() => (selected = d)}
        >
          {d.toLocaleDateString(dateLocale(), { weekday: 'short' }).slice(0, 2)}<b>{d.getDate()}</b>
        </button>
      {/each}
    </div>
    {#if loadingWeek}<p class="empty-state">{t("Loading schedule…","Đang tải lịch…")}</p>
    {:else}
      {#each todayEvents as e, i (e.id)}
        <button
          class="event"
          onclick={() =>
            inspect(
              e.title,
              shortDate(selected) +
                ' · ' +
                (e.allDay ? t("All day","Cả ngày") : time(e.startAt) + ' – ' + time(e.endAt)) +
                '\n' +
                (e.description ?? '')
            )}
        >
          <i style:background={['#299b81', '#759ed6', '#dfa054'][i % 3]}></i><span
            ><strong>{e.title}</strong><small
              >{e.allDay ? t("All day","Cả ngày") : time(e.startAt) + ' – ' + time(e.endAt)}</small
            ></span
          ><ChevronRight size={15} />
        </button>
      {:else}<p class="quiet">{t("No events for", "Không có sự kiện vào ngày")} {shortDate(selected)}.</p>{/each}
    {/if}
    {#if session.user}<a href={resolve('/(app)/calendar')} class="see mt-2"
        >{t("Open calendar","Mở lịch")}<ArrowRight size={14} /></a
      >{/if}
  </section>
  {#each [true, false] as isNotes (isNotes)}
    <section class="surface panel recent">
      <div class="panel-head">
        <h2>
          {#if isNotes}<NotebookPen size={19} />{t("Recent notes", "Ghi chú gần đây")}{:else}<Files size={19} />{t("Recent documents", "Tài liệu gần đây")}{/if}
        </h2>
        {#if session.user}<a class="see" href={isNotes ? resolve('/(app)/notes') : resolve('/(app)/documents')}
            >{t("View all","Xem tất cả")}<ArrowUpRight size={15} /></a
          >{/if}
      </div>
      {#each isNotes ? notes : files as item (item.id)}
        <button
          class="entry"
          onclick={() =>
            goto(
              (isNotes ? resolve('/(app)/notes') + '?noteId=' : resolve('/(app)/documents') + '?docId=') +
                encodeURIComponent(item.id)
            )}
        >
          <span class="entry-icon" class:paper={isNotes}
            >{#if isNotes}<StickyNote size={17} />{:else}<FileText size={17} />{/if}</span
          ><strong>{item.title}</strong>
          {#if item.pinned}<Pin size={14} />{/if}
          <small>{item.detail}</small>
        </button>
      {:else}
        <div class="quiet">
          {busy ? t("Loading…","Đang tải…") : isNotes ? t("No notes yet.","Chưa có ghi chú.") : t("No documents yet.","Chưa có tài liệu.")}
          {#if canEdit && !busy}<a
              class="see"
              href={isNotes ? resolve('/(app)/notes') + '?new=1' : resolve('/(app)/documents') + '?upload=1'}
              >{isNotes ? t("Write a note","Viết ghi chú") : t("Upload files","Tải tệp lên")} <ArrowRight size={14} /></a
            >{/if}
        </div>
      {/each}
    </section>
  {/each}
</div>
{#if showPlanner && session.user && canEdit}
  <AiPlannerModal
    workspaceId={session.activeWorkspaceId ?? undefined}
    tasks={savedTasks.filter(open)}
    onClose={() => (showPlanner = false)}
    onApplied={() => {
      showPlanner = false;
      reload++;
    }}
  />
{/if}
<dialog bind:this={dialog} aria-label={t("Details","Chi tiết")}>
  <div class="panel-head">
    <h2>{entry.title}</h2>
    <button class="icon-btn" aria-label={t("Close","Đóng")} onclick={() => dialog.close()}><X size={18} /></button>
  </div>
  <p class="whitespace-pre-line break-words">{entry.detail}</p>
</dialog>


<style>
  .welcome {
    border-radius: 18px;
    background: var(--paper);
    color: var(--ink);
    border: 1px solid var(--line);
    overflow: hidden;
    padding: 28px 34px;
    isolation: isolate;
    position: relative;
  }
  .welcome::before,
  .welcome::after {
    content: '';
    position: absolute;
    inset: 0;
    pointer-events: none;
  }
  .welcome::before {
    background: url('/horizon.svg') right center/auto 100% no-repeat;
    filter: grayscale(1);
    opacity: 0.55;
    z-index: -2;
  }
  .welcome::after {
    background: linear-gradient(90deg, var(--paper) 18%, color-mix(in srgb, var(--paper) 94%, transparent) 43%, transparent 85%);
    z-index: -1;
  }
  :global(html[data-theme='dark']) .welcome::before {
    filter: grayscale(1) invert(1);
    opacity: 0.3;
  }
  .date,
  .actions,
  .panel-head,
  h2,
  .see,
  .filters,
  .task,
  .meta,
  .due,
  .priority,
  .month,
  .event,
  .entry {
    display: flex;
    align-items: center;
  }
  .date {
    gap: 8px;
    font-weight: 510;
    font-size: 13px;
    color: var(--muted);
  }
  h1 {
    font-size: clamp(28px, 2.4vw, 40px);
    line-height: 1.2;
    font-weight: 660;
    letter-spacing: -0.045em;
    margin: 12px 0 5px;
    max-width: 63%;
    overflow-wrap: anywhere;
  }
  .welcome p {
    font-size: 14px;
    color: var(--muted);
  }
  .welcome strong {
    font-weight: 640;
    color: var(--ink);
  }
  .actions {
    margin-top: 22px;
    gap: 10px;
    flex-wrap: wrap;
  }
  .welcome .btn-secondary {
    background: var(--paper);
    color: var(--ink);
    border-color: var(--line);
  }
  .welcome .btn-secondary:hover {
    background: var(--soft);
  }
  .overview-grid {
    display: grid;
    grid-template-columns: minmax(0, 1.4fr) minmax(0, 1fr);
    gap: 22px;
    margin-top: 22px;
  }
  .panel {
    padding: 18px 24px 16px;
  }
  .panel-head {
    justify-content: space-between;
    min-height: 36px;
    gap: 8px;
    margin-bottom: 9px;
  }
  h2 {
    font-weight: 640;
    font-size: 17px;
    gap: 10px;
    overflow-wrap: anywhere;
  }
  h2 :global(svg) {
    color: var(--accent);
  }
  .see {
    color: var(--accent);
    gap: 4px;
    font-weight: 570;
    font-size: 12px;
    flex-shrink: 0;
    min-height: 30px;
  }
  .see:hover {
    text-decoration: underline;
  }
  .filters {
    gap: 24px;
    border-bottom: 1px solid var(--line);
    margin-bottom: 4px;
  }
  .filters button {
    padding: 8px 0 12px;
    font-size: 13px;
    font-weight: 520;
    color: var(--muted);
    border-bottom: 2px solid transparent;
    margin-bottom: -1px;
  }
  .filters button[aria-pressed='true'] {
    color: var(--accent);
    border-color: var(--accent);
    font-weight: 620;
  }
  .filters span {
    background: var(--tint);
    border-radius: 6px;
    margin-left: 7px;
    padding: 2px 6px;
    font-size: 11px;
    color: var(--accent);
  }
  .task {
    min-height: 69px;
    gap: 6px;
    border-bottom: 1px solid var(--line);
  }
  .task:last-of-type {
    border: none;
  }
  .check {
    margin-left: -9px;
    width: 36px;
    min-height: 44px;
    display: grid;
    place-items: center;
    flex-shrink: 0;
  }
  .check span {
    display: grid;
    place-items: center;
    border: 1.5px solid var(--muted);
    border-radius: 50%;
    width: 18px;
    height: 18px;
  }
  .check:not(:disabled):hover span,
  .done .check span {
    border-color: var(--accent);
    background: var(--tint);
    color: var(--accent);
  }
  .done strong {
    text-decoration: line-through;
    color: var(--muted);
  }
  .task-name {
    flex: 1;
    text-align: left;
    min-width: 0;
    padding: 10px 0;
  }
  .task-name:hover strong {
    color: var(--accent);
  }
  .panel strong {
    font-weight: 555;
    color: var(--ink);
    font-size: 14px;
    overflow-wrap: anywhere;
  }
  .meta,
  .event small,
  .entry small {
    gap: 6px;
    color: var(--muted);
    font-size: 12px;
  }
  .meta {
    margin-top: 4px;
  }
  .meta > span:first-of-type {
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
  }
  .meta i {
    width: 7px;
    height: 7px;
    border-radius: 50%;
    flex-shrink: 0;
  }
  .due {
    gap: 4px;
    flex-shrink: 0;
  }
  .meta span + .due {
    margin-left: 6px;
    border-left: 1px solid var(--line);
    padding-left: 10px;
  }
  .priority {
    font-weight: 520;
    gap: 5px;
    font-size: 11.5px;
    min-width: 72px;
    justify-content: flex-start;
  }
  .priority :global(svg) {
    fill: currentColor;
    stroke-width: 1.3;
  }
  .High,
  .Urgent,
  .late {
    color: #bb4b3c;
  }
  .Medium {
    color: #996219;
  }
  .Low {
    color: #347a72;
  }
  :global([data-theme='dark']) .High,
  :global([data-theme='dark']) .Urgent,
  :global([data-theme='dark']) .late {
    color: #ffaca1;
  }
  :global([data-theme='dark']) .Medium {
    color: #efc170;
  }
  :global([data-theme='dark']) .Low {
    color: #6fc5af;
  }
  .month strong {
    font-size: 13px;
    flex: 1;
  }
  .month {
    margin-right: -10px;
  }
  .today {
    padding: 2px 10px;
    background: var(--soft);
    border-radius: 7px;
  }
  .week {
    display: grid;
    grid-template-columns: repeat(7, minmax(0, 1fr));
    gap: 4px;
    border-bottom: 1px solid var(--line);
    padding: 5px 0 14px;
    margin-bottom: 9px;
  }
  .week button {
    font-size: 11px;
    color: var(--muted);
    padding: 6px 0 5px;
    border-radius: 10px;
    position: relative;
  }
  .week b {
    display: block;
    color: var(--ink);
    font-weight: 580;
    font-size: 14px;
    margin-top: 2px;
  }
  .week button:after {
    content: '';
    display: block;
    margin: 3px auto 0;
    width: 4px;
    height: 4px;
    border-radius: 50%;
  }
  .week .has-event:after {
    background: currentColor;
  }
  .week button:hover,
  .event:hover,
  .entry:hover {
    background: var(--faint);
  }
  .week [aria-pressed='true'],
  .week [aria-pressed='true']:hover {
    color: var(--on-primary);
    background: var(--primary);
  }
  .week [aria-pressed='true'] b {
    color: var(--on-primary);
  }
  .event,
  .entry {
    width: 100%;
    text-align: left;
    padding: 9px 8px;
    gap: 12px;
    border-radius: 8px;
    color: var(--muted);
  }
  .event span,
  .entry strong {
    flex: 1;
    min-width: 0;
  }
  .event strong,
  .event small {
    display: block;
  }
  .event i {
    width: 3px;
    border-radius: 2px;
    align-self: stretch;
  }
  .event strong,
  .entry strong {
    font-size: 13px;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
  }
  .entry-icon {
    display: grid;
    place-items: center;
    width: 32px;
    height: 34px;
    border-radius: 8px;
    background: #e7f0fc;
    color: #426d9d;
  }
  .paper {
    background: #fff2d7;
    color: #996219;
  }
  .entry small {
    flex-shrink: 0;
  }
  .notice,
  .quiet {
    padding: 14px 0;
    font-size: 13px;
    color: var(--muted);
  }
  .notice {
    color: var(--accent);
  }
  @media (max-width: 1210px) {
    .welcome::after {
      background: linear-gradient(90deg, var(--paper) 12%, color-mix(in srgb, var(--paper) 94%, transparent) 50%, transparent);
    }
    .panel {
      padding: 15px 18px;
    }
    .overview-grid {
      gap: 16px;
    }
    .filters {
      gap: 17px;
    }
  }
</style>
