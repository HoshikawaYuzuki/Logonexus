<script lang="ts">
  import { t, dateLocale } from '#lib/i18n.svelte.js';
  import DateTimeField from "#lib/components/DateTimeField.svelte";
  import { calendarIcs } from "#lib/utils/calendarIcs.js";
  import { page } from '$app/state';
  import { replaceState } from '$app/navigation';
  import { tick, untrack } from 'svelte';
  import Plus from '@lucide/svelte/icons/plus';
  let handledCreateUrl = $state('');
  import { getLoginUrl } from '#lib/api/authApi.js';
  import {
    createCalendarEvent,
    deleteCalendarEvent,
    updateCalendarEvent,
  } from '#lib/api/calendarApi.js';
  import { ApiHttpError } from '#lib/api/http.js';
  import { loadWorkspaceAgenda } from '#lib/api/navigationData.js';
  import { listTaskSummaries } from '#lib/api/tasksApi.js';
  import type {
    AgendaResponseDto,
    CalendarEventDto,
    ProjectDto,
    TaskItemDto,
  } from '#lib/api/types.js';
  import { listProjects } from '#lib/api/workspaceApi.js';
  import AiPlannerModal from '#lib/components/AiPlannerModal.svelte';
  import { workspaceSession } from '#lib/stores/session.svelte.js';
  import {
    buildCalendarMonthGrid,
    buildCalendarRangeBounds,
    buildCalendarWeekDays,
    formatCalendarPeriodLabel,
    fromLocalDateTimeInput,
    partitionAgendaByDay,
    shiftCalendarAnchor,
    toDateKey,
    toLocalDateTimeInput,
  } from '#lib/utils/workspaceHelpers.js';

  let workspace = $derived(workspaceSession.activeWorkspace);
  let projects = $state<ProjectDto[]>([]);
  let tasks = $state<import('#lib/api/tasksApi.js').TaskSummaryDto[]>([]);
  let agenda = $state<AgendaResponseDto | null>(null);

  let viewMode = $state<'month' | 'week'>('month');
  let anchorDate = $state(new Date());
  let selectedDateKey = $state(toDateKey(new Date()));

  let editingEventId = $state<string | null>(null);
  let showEventForm = $state(false);
  let eventTitle = $state('');
  let eventDescription = $state('');
  let eventStartLocal = $state('');
  let eventEndLocal = $state('');
  let eventAllDay = $state(false);
  let eventProjectId = $state('');
  let eventTaskId = $state('');
  let eventParentId = $state('');
  let repeatWeeks = $state(1);

  let loading = $state(false);
  let busy = $state(false);
  let showPlannerModal = $state(false);
  let error = $state<string | null>(null);

  let weekdayLabels = $derived([t('Mon','T2'),t('Tue','T3'),t('Wed','T4'),t('Thu','T5'),t('Fri','T6'),t('Sat','T7'),t('Sun','CN')]);
  let todayKey = toDateKey(new Date());

  let gridCells = $derived(
    viewMode === 'month'
      ? buildCalendarMonthGrid(anchorDate.getFullYear(), anchorDate.getMonth())
      : buildCalendarWeekDays(anchorDate)
  );

  let dayBuckets = $derived(
    partitionAgendaByDay(
      agenda,
      gridCells.map((c) => c.dateKey)
    )
  );

  let selectedDayAgenda = $derived(
    dayBuckets[selectedDateKey] ?? { events: [], tasks: [] }
  );

  let periodLabel = $derived(viewMode === 'month' ? anchorDate.toLocaleDateString(dateLocale(),{month:'long',year:'numeric'}) : formatCalendarPeriodLabel(anchorDate,viewMode,gridCells,dateLocale()));

  let agendaRequest = 0;
  let disposed = false;
  let visibleRangeKey = '';
  let referenceScope = '';
  let referencesRequest = 0;
  let referencesLoaded = $state(false);
  let referencesPending: Promise<void> | null = null;

  function currentScope() {
    const userId = workspaceSession.user?.id;
    const workspaceId = workspaceSession.activeWorkspaceId;
    return !workspaceSession.loading && userId && workspaceId ? { userId, workspaceId } : null;
  }

  async function reloadCalendar() {
    const scope = currentScope();
    const bounds = buildCalendarRangeBounds(gridCells);
    if (!scope || !bounds || disposed) return;
    const { userId, workspaceId } = scope;
    const key = `${userId}/${workspaceId}/${bounds.fromIso}/${bounds.toIso}`;
    const request = ++agendaRequest;
    const active = () => !disposed && request === agendaRequest &&
      workspaceSession.user?.id === userId && workspaceSession.activeWorkspaceId === workspaceId;
    if (visibleRangeKey !== key) agenda = null;
    visibleRangeKey = key;
    error = null;
    const fresh = loadWorkspaceAgenda(userId, workspaceId, bounds.fromIso, bounds.toIso);
    loading = !agenda;
    try {
      const newest = await fresh;
      if (active()) agenda = newest;
    } catch (e) {
      if (active()) {
        if (e instanceof ApiHttpError && [401, 403, 404].includes(e.status)) agenda = null;
        error = e instanceof Error ? e.message : t("Failed to load calendar agenda.", "Không tải được lịch.");
      }
    } finally {
      if (active()) loading = false;
    }
  }

  function loadReferences(force = false): Promise<void> {
    const scope = currentScope();
    if (!scope || disposed) return Promise.resolve();
    if (referencesPending) return referencesPending;
    if (referencesLoaded && !force) return Promise.resolve();
    const { userId, workspaceId } = scope;
    const request = ++referencesRequest;
    const active = () => !disposed && request === referencesRequest &&
      workspaceSession.user?.id === userId && workspaceSession.activeWorkspaceId === workspaceId;
    referencesPending = Promise.all([listProjects({ workspaceId }), listTaskSummaries(workspaceId)])
      .then(([projectList, taskList]) => {
        if (!active()) return;
        projects = projectList;
        tasks = taskList.filter((task) => task.status !== 'Archived');
        referencesLoaded = true;
      }).catch((e) => {
        if (active()) {
          error = e instanceof Error ? e.message : t('Unable to load event options.', 'Không tải được tùy chọn sự kiện.');
          if (!referencesLoaded) { showEventForm = false; showPlannerModal = false; }
        }
      }).finally(() => {
        if (active()) referencesPending = null;
      });
    return referencesPending;
  }

  async function afterPlannerApplied() {
    await Promise.all([reloadCalendar(), loadReferences(true)]);
  }

  function exportCalendar() {
    const blob = new Blob([calendarIcs(agenda?.events ?? [])], {type:'text/calendar;charset=utf-8'});
    const url = URL.createObjectURL(blob); const a=document.createElement('a');
    a.href=url; a.download='logonexus-calendar.ics'; a.click(); URL.revokeObjectURL(url);
  }
  let eventMap = $derived(new Map((agenda?.events ?? []).map(e=>[e.id,e])));
  let parent = $derived(eventMap.get(eventParentId));
  function orderedEvents(events:CalendarEventDto[]) {
    const groups = new Map<string,CalendarEventDto[]>();
    const ids = new Set(events.map(e=>e.id));
    for(const event of events){
      const key = event.parentEventId && ids.has(event.parentEventId) ? event.parentEventId : "";
      const group = groups.get(key) ?? [];
      group.push(event); groups.set(key,group);
    }
    const stack = [...(groups.get("") ?? [])].reverse();
    const result:CalendarEventDto[]=[];
    while(stack.length){const event=stack.pop()!; result.push(event);stack.push(...(groups.get(event.id)??[]).reverse());}
    return result;
  }
  function canParent(ev:CalendarEventDto){
    for(let p:CalendarEventDto|undefined=ev;p;p=eventMap.get(p.parentEventId??"")) if(p.id===editingEventId)return false;
    return true;
  }
  function depth(ev:CalendarEventDto) {
    let n=0, id=ev.parentEventId; const seen=new Set<string>();
    while(id && !seen.has(id)){seen.add(id);n++;id=eventMap.get(id)?.parentEventId;}
    return n;
  }
  function addChild(ev:CalendarEventDto) {
    selectedDateKey=toDateKey(new Date(ev.startAt));openNewEventForm(selectedDateKey);eventParentId=ev.id;eventStartLocal=toLocalDateTimeInput(ev.startAt);eventEndLocal=toLocalDateTimeInput(ev.endAt);void tick().then(()=>{document.getElementById("cal-ev-title")?.focus();document.getElementById("event-editor")?.scrollIntoView({block:"center",behavior:"smooth"});});
  }
  function shiftPeriod(direction: -1 | 1) {
    anchorDate = shiftCalendarAnchor(anchorDate, viewMode, direction);
  }

  function jumpToToday() {
    const now = new Date();
    anchorDate = now;
    selectedDateKey = toDateKey(now);
  }

  function openDayDetails(dateKey: string) {
    selectedDateKey = dateKey;
    const events = dayBuckets[dateKey]?.events ?? [];
    if (events.length === 1) {
      openEditEventForm(events[0]);
      return;
    }
    showDayAgenda();
  }

  function showDayAgenda() {
    showEventForm = false;
    void tick().then(() => document.getElementById('day-agenda')?.scrollIntoView({ block: 'start', behavior: 'smooth' }));
  }

  function openNewEventForm(dateKey?: string) {
    const baseKey = dateKey ?? selectedDateKey;
    editingEventId = null;
    eventTitle = '';
    eventDescription = '';
    eventAllDay = false;
    eventProjectId = '';
    eventTaskId = '';
    eventParentId = ''; repeatWeeks = 1;
    eventStartLocal = `${baseKey}T09:00`;
    eventEndLocal = `${baseKey}T10:00`;
    showEventForm = true;
    void tick().then(() => document.getElementById('cal-ev-title')?.scrollIntoView({ block: 'center', behavior: 'smooth' }));
  }

  function openEditEventForm(ev: CalendarEventDto) {
    if (!canWrite) return showDayAgenda();
    editingEventId = ev.id;
    eventTitle = ev.title;
    eventDescription = ev.description ?? '';
    eventAllDay = ev.allDay;
    eventProjectId = ev.projectId ?? '';
    eventTaskId = ev.taskItemId ?? '';
    eventParentId = ev.parentEventId ?? ''; repeatWeeks = 1;
    eventStartLocal = toLocalDateTimeInput(ev.startAt);
    eventEndLocal = toLocalDateTimeInput(ev.endAt);
    showEventForm = true;
    void tick().then(() => document.getElementById('cal-ev-title')?.scrollIntoView({ block: 'center', behavior: 'smooth' }));
  }

  async function handleSaveEvent(e: SubmitEvent) {
    e.preventDefault();
    const scope = currentScope();
    if (!eventTitle.trim() || !scope || !canWrite || busy) return;
    const active = () => !disposed && workspaceSession.user?.id === scope.userId && workspaceSession.activeWorkspaceId === scope.workspaceId;
    const startIso = fromLocalDateTimeInput(eventStartLocal);
    const endIso = fromLocalDateTimeInput(eventEndLocal);
    if (!startIso || !endIso) {
      error = t("Valid Start and End date/times are required.","Hãy nhập ngày giờ bắt đầu và kết thúc hợp lệ.");
      return;
    }

    busy = true;
    error = null;
    try {
      if (editingEventId) {
        await updateCalendarEvent(editingEventId, {
          title: eventTitle.trim(),
          description: eventDescription.trim() || null,
          startAt: startIso,
          endAt: endIso,
          allDay: eventAllDay,
          projectId: eventProjectId || null,
          taskItemId: eventTaskId || null,
          parentEventId: eventParentId || null,
        });
      } else {
        await createCalendarEvent({
          repeatWeeks: eventParentId ? 1 : repeatWeeks,
          title: eventTitle.trim(),
          description: eventDescription.trim() || null,
          startAt: startIso,
          endAt: endIso,
          allDay: eventAllDay,
          projectId: eventProjectId || null,
          taskItemId: eventTaskId || null,
          parentEventId: eventParentId || null,
          workspaceId: scope.workspaceId,
        });
      }
      if (!active()) return;
      showEventForm = false;
      await reloadCalendar();
    } catch (e) {
      if (active()) error = e instanceof Error ? e.message : t("Unable to save calendar event.","Không lưu được sự kiện.");
    } finally {
      if (active()) busy = false;
    }
  }

  async function handleDeleteEvent(eventId: string) {
    const scope = currentScope();
    if (!scope || !canWrite || busy) return;
    const active = () => !disposed && workspaceSession.user?.id === scope.userId && workspaceSession.activeWorkspaceId === scope.workspaceId;
    busy = true;
    error = null;
    try {
      await deleteCalendarEvent(eventId);
      if (!active()) return;
      if (editingEventId === eventId) showEventForm = false;
      await reloadCalendar();
    } catch (e) {
      if (active()) error = e instanceof Error ? e.message : t("Unable to delete calendar event.","Không xóa được sự kiện.");
    } finally {
      if (active()) busy = false;
    }
  }

  let openedReminder=$state('');
  let focusedReminder=$state('');
  $effect(()=>{
    const id=page.url.searchParams.get('eventId');
    const at=page.url.searchParams.get('at');
    if(id && at && openedReminder!==id+at){openedReminder=id+at; const date=new Date(at);if(!Number.isNaN(date.getTime())){anchorDate=date;selectedDateKey=toDateKey(date);}}
    const event=agenda?.events.find(e=>e.id===id);
    if(event && focusedReminder!==id){focusedReminder=id??'';openEditEventForm(event);void tick().then(()=>document.getElementById('day-agenda')?.scrollIntoView({block:'start'}));}
  });
  let canWrite = $derived(workspaceSession.canWriteActiveWorkspace);

  $effect(() => {
    const scope = currentScope();
    const bounds = buildCalendarRangeBounds(gridCells);
    const scopeKey = scope ? `${scope.userId}/${scope.workspaceId}` : '';
    untrack(() => {
      if (referenceScope !== scopeKey) {
        referenceScope = scopeKey;
        referencesRequest++;
        referencesPending = null;
        referencesLoaded = false;
        projects = [];
        tasks = [];
        showEventForm = false;
        showPlannerModal = false;
        busy = false;
        focusedReminder = '';
      }
      if (scope && bounds) void reloadCalendar();
      else {
        agendaRequest++;
        agenda = null;
        loading = false;
        visibleRangeKey = '';
      }
    });
    return () => { agendaRequest++; };
  });
  $effect(() => {
    if ((showEventForm || showPlannerModal) && currentScope()) untrack(() => { void loadReferences(); });
  });
  $effect(() => () => {
    disposed = true;
    agendaRequest++;
    referencesRequest++;
  });
  $effect(() => {
    const request = page.url.searchParams.get('new');
    const requestKey = page.url.href;
    if (request === '1' && canWrite && currentScope() && handledCreateUrl !== requestKey) {
      handledCreateUrl = requestKey;
      openNewEventForm();
      const url = new URL(page.url.href); url.searchParams.delete('new'); replaceState(url, page.state);
      void tick().then(() => document.getElementById('day-agenda')?.scrollIntoView({ block: 'start' }));
    }
    if (request !== '1') handledCreateUrl = '';
  });
</script>

<div class="work-page space-y-6">
  <div class="page-heading">
    <div>
      <h1 class="text-xl font-bold">{t("Calendar","Lịch")}</h1>
      <button class="btn-secondary" onclick={exportCalendar}>{t("Export visible calendar (.ics)","Xuất lịch đang xem (.ics)")}</button>
      <p class="text-xs text-slate-500">
        {t("Events and task deadlines.","Sự kiện và hạn công việc.")}
      </p>
    </div>

    {#if workspaceSession.user}
      <div class="flex flex-wrap items-center gap-2 text-xs">
        <div class="inline-flex rounded-lg border border-slate-300 dark:border-slate-700 overflow-hidden">
          <button
            type="button"
            onclick={() => (viewMode = 'month')}
            class="px-3 py-1.5 font-medium {viewMode === 'month'
              ? 'bg-blue-600 text-white'
              : 'bg-white dark:bg-slate-900'}"
          >
            {t("Month","Tháng")}
          </button>
          <button
            type="button"
            onclick={() => (viewMode = 'week')}
            class="px-3 py-1.5 font-medium {viewMode === 'week'
              ? 'bg-blue-600 text-white'
              : 'bg-white dark:bg-slate-900'}"
          >
            {t("Week","Tuần")}
          </button>
        </div>
        <button
          type="button"
          onclick={() => shiftPeriod(-1)}
          class="px-2.5 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 hover:bg-slate-100 dark:hover:bg-slate-800"
        >
          {t("← Prev","← Trước")}
        </button>
        <button
          type="button"
          onclick={jumpToToday}
          class="px-2.5 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 hover:bg-slate-100 dark:hover:bg-slate-800"
        >
          {t("Today","Hôm nay")}
        </button>
        <button
          type="button"
          onclick={() => shiftPeriod(1)}
          class="px-2.5 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 hover:bg-slate-100 dark:hover:bg-slate-800"
        >
          {t("Next →","Sau →")}
        </button>
        <button
          type="button"
          onclick={() => (showPlannerModal = true)}
          disabled={!canWrite}
          class="px-3 py-1.5 rounded-lg bg-indigo-600 hover:bg-indigo-700 text-white font-semibold disabled:opacity-50"
        >
          {t("Plan with AI","Lập lịch với AI")}
        </button>
        <button
          type="button"
          onclick={() => openNewEventForm()}
          disabled={!canWrite}
          class="px-3.5 py-1.5 rounded-lg bg-blue-600 hover:bg-blue-700 text-white font-semibold disabled:opacity-50"
        >
          <Plus size={16} class="inline" /> {t("New event","Tạo sự kiện")}
        </button>
      </div>
    {/if}
  </div>

  {#if !workspaceSession.loading && !workspaceSession.user}
    <div class="rounded-xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-8 text-center space-y-3">
      <p class="text-sm text-slate-600 dark:text-slate-300">
        {t("Sign in with Google to view and schedule workspace calendar events and deadlines.", "Đăng nhập bằng Google để xem và sắp xếp sự kiện, thời hạn trong lịch của không gian.")}
      </p>
      <a
        href={getLoginUrl('/calendar')}
        class="inline-block px-4 py-2 rounded-lg bg-blue-600 hover:bg-blue-700 text-white text-xs font-semibold"
      >
        {t("Sign in with Google", "Đăng nhập bằng Google")}
      </a>
    </div>
  {:else if workspaceSession.user}
    {#if error}
      <div class="p-3 rounded-lg bg-red-50 dark:bg-red-950/30 border border-red-200 dark:border-red-900 text-xs text-red-700 dark:text-red-400">
        {error}
      </div>
    {/if}

    <div class="calendar-layout">
      <!-- Calendar Grid -->
      <section class="min-w-0 rounded-xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 shadow-sm space-y-3">
        <div class="flex items-center justify-between">
          <h2 class="text-base font-semibold">{periodLabel}</h2>
          {#if loading}
            <span class="text-xs text-slate-400">{t('Syncing agenda…','Đang đồng bộ lịch…')}</span>
          {/if}
        </div>

        <div class="grid grid-cols-7 gap-1 text-center text-[11px] font-semibold text-slate-500">
          {#each weekdayLabels as label (label)}
            <div class="py-1">{label}</div>
          {/each}
        </div>

        <div class="grid grid-cols-7 gap-1">
          {#each gridCells as cell (cell.dateKey)}
            {@const bucket = dayBuckets[cell.dateKey] ?? { events: [], tasks: [] }}
            <div
              class="calendar-day min-w-0 min-h-[112px] p-1.5 rounded-lg border text-left flex flex-col gap-1 transition-colors {selectedDateKey === cell.dateKey
                ? 'border-blue-500 bg-blue-50/30 dark:bg-blue-950/20'
                : 'border-slate-200 dark:border-slate-800 hover:bg-slate-50 dark:hover:bg-slate-800/30'} {!cell.inCurrentMonth && viewMode === 'month'
                ? 'opacity-45'
                : ''}"
            >
              <button
                type="button"
                class="calendar-day-select"
                aria-label={t("Show events for ","Xem sự kiện ngày ") + cell.dateKey}
                aria-controls="day-agenda"
                aria-pressed={selectedDateKey === cell.dateKey}
                onclick={() => openDayDetails(cell.dateKey)}
              ></button>
              <div class="calendar-day-heading flex items-center justify-between w-full text-[11px]">
                <span class="font-semibold {cell.dateKey === todayKey
                  ? 'px-1.5 py-0.5 rounded-full bg-blue-600 text-white'
                  : 'text-slate-700 dark:text-slate-300'}">
                  {cell.date.getDate()}
                </span>
                {#if bucket.events.length + bucket.tasks.length > 0}
                  <span class="text-[10px] text-slate-400 font-mono">
                    {bucket.events.length + bucket.tasks.length}
                  </span>
                {/if}
              </div>

              {#if bucket.events.length + bucket.tasks.length > 0}
                <span class="calendar-dot hidden h-1.5 w-1.5 rounded-full bg-blue-600 mx-auto" aria-hidden="true"></span>
              {/if}
              <div class="calendar-cell-events space-y-0.5 w-full overflow-hidden">
                {#each orderedEvents(bucket.events).slice(0, 3) as ev (ev.id)}
                  <div
                    class="px-1.5 py-0.5 rounded text-[10px] text-white font-medium flex gap-1 items-center"
                    style="background-color: {ev.projectColor || '#0d9488'}"
                  >
                    <button type="button" class="truncate min-w-0 flex-1 text-left" title={ev.title} onclick={() => {selectedDateKey=cell.dateKey;openEditEventForm(ev);}}>{ev.parentEventId ? "↳ " : ""}{ev.title}{#if (agenda?.events??[]).some(e=>e.parentEventId===ev.id)} · {(agenda?.events??[]).filter(e=>e.parentEventId===ev.id).length} {t("children","con")}{/if}</button>
                    {#if canWrite}<button type="button" class="shrink-0 rounded px-1 hover:bg-white/25" title={t("Add child event","Thêm sự kiện con")} aria-label={t("Add child event for ","Thêm sự kiện con cho ") + ev.title} onclick={() => addChild(ev)}>+</button>{/if}
                  </div>
                {/each}
                {#each bucket.tasks.slice(0, 2) as task (task.id)}
                  <div class="px-1.5 py-0.5 rounded text-[10px] truncate bg-amber-100 dark:bg-amber-950/60 text-amber-800 dark:text-amber-300">
                    {t("Due: ","Hạn: ")}{task.title}
                  </div>
                {/each}
              </div>
            </div>
          {/each}
        </div>
      </section>

      <!-- Selected Day Agenda & Event Form -->
      <aside id="day-agenda" class="min-w-0 space-y-4">
        <div class="rounded-xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 shadow-sm space-y-3 text-xs">
          <div class="flex items-center justify-between">
            <h3 class="font-semibold text-sm">{selectedDateKey}</h3>
            <button
              type="button"
              disabled={!canWrite} onclick={() => openNewEventForm(selectedDateKey)}
              class="text-blue-600 hover:underline font-medium"
            >
              {t("+ Add Event","+ Tạo sự kiện")}
            </button>
          </div>

          <p class="tree-help">{t('Choose an event below and use Add child event to build its schedule.','Chọn một sự kiện bên dưới rồi bấm Thêm sự kiện con để xây dựng chương trình.')}</p>
          <div class="space-y-2">
            <div class="text-[11px] font-semibold uppercase text-slate-400">
              {t('Events','Sự kiện')} ({selectedDayAgenda.events.length})
            </div>
            {#each orderedEvents(selectedDayAgenda.events) as ev (ev.id)}
              <div class="event-tree-card p-2.5 rounded-lg border border-slate-100 dark:border-slate-800 bg-slate-50/70 dark:bg-slate-800/40 space-y-1" style:margin-left={Math.min(depth(ev),4)*12+"px"}>
                <div class="font-semibold text-slate-900 dark:text-slate-100">{ev.parentEventId?'↳ ':''}{ev.title}<span class="event-level">{t('Level','Cấp')} {depth(ev)+1} · {(agenda?.events??[]).filter(e=>e.parentEventId===ev.id).length} {t('children','sự kiện con')}</span></div>
                {#if ev.parentEventId}<p class="text-xs text-slate-500">{t('Within','Thuộc')} {agenda?.events.find(e=>e.id===ev.parentEventId)?.title ?? t("parent event","sự kiện cha")}</p>{/if}
                {#if canWrite}<button class="btn-primary child-action" onclick={()=>addChild(ev)}>＋ {t('Add child event','Thêm sự kiện con')}</button>{/if}
                <div class="text-[11px] text-slate-500">
                  {ev.allDay
                    ? t("All day","Cả ngày")
                    : `${new Date(ev.startAt).toLocaleTimeString(dateLocale(), { hour: '2-digit', minute: '2-digit' })} – ${new Date(ev.endAt).toLocaleTimeString(dateLocale(), { hour: '2-digit', minute: '2-digit' })}`}
                </div>
                {#if ev.description}
                  <p class="text-slate-600 dark:text-slate-300">{ev.description}</p>
                {/if}
                <div class="flex gap-2 pt-1 text-[11px]">
                  <button type="button" disabled={!canWrite} onclick={() => openEditEventForm(ev)} class="text-blue-600 hover:underline">
                    {t("Edit","Sửa")}
                  </button>
                  <button type="button" disabled={!canWrite} onclick={() => handleDeleteEvent(ev.id)} class="text-red-600 hover:underline">
                    {t("Delete","Xóa")}
                  </button>
                </div>
              </div>
            {:else}
              <p class="text-slate-400 italic">{t("No events scheduled.","Chưa có sự kiện.")}</p>
            {/each}
          </div>

          <div class="space-y-2 pt-2 border-t border-slate-100 dark:border-slate-800">
            <div class="text-[11px] font-semibold uppercase text-slate-400">
              {t('Task deadlines & blocks','Hạn và khung giờ công việc')} ({selectedDayAgenda.tasks.length})
            </div>
            {#each selectedDayAgenda.tasks as task (task.id)}
              <a
                href={`/tasks?taskId=${encodeURIComponent(task.id)}`}
                class="block p-2.5 rounded-lg border border-amber-200 dark:border-amber-900/50 bg-amber-50/50 dark:bg-amber-950/20 hover:border-amber-400"
              >
                <div class="font-semibold">{task.title}</div>
                <div class="text-[11px] text-slate-500">
                  {t(task.status,({Todo:'Cần làm',InProgress:'Đang làm',Done:'Hoàn tất',Archived:'Lưu trữ'} as Record<string,string>)[task.status]??task.status)} · {t(task.priority,({Low:'Thấp',Medium:'Vừa',High:'Cao',Urgent:'Khẩn cấp'} as Record<string,string>)[task.priority]??task.priority)}
                </div>
              </a>
            {:else}
              <p class="text-slate-400 italic">{t("No task deadlines on this day.","Không có công việc đến hạn hôm nay.")}</p>
            {/each}
          </div>
        </div>

        {#if (showEventForm || showPlannerModal) && !referencesLoaded}<p role="status">{t("Loading event options…", "Đang tải tùy chọn sự kiện…")}</p>{/if}
        {#if showEventForm && referencesLoaded}
          {#if parent}<div class="parent-context"><strong>{t('Adding within','Sự kiện thuộc')} {parent.title}</strong><p>{new Date(parent.startAt).toLocaleString(dateLocale())} – {new Date(parent.endAt).toLocaleString(dateLocale())}</p></div>{/if}
          <form id="event-editor"
            onsubmit={handleSaveEvent}
            class="rounded-xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 shadow-sm space-y-3 text-xs"
          >
            <div class="flex items-center justify-between">
              <h3 class="font-semibold text-sm">
                {editingEventId ? t("Edit Event","Sửa sự kiện") : t("Create Event","Tạo sự kiện")}
              </h3>
              <button
                type="button"
                onclick={() => (showEventForm = false)}
                class="text-slate-400 hover:text-slate-600"
              >
                {t("Close","Đóng")}
              </button>
            </div>

            <div>
              <label for="cal-ev-title" class="block font-medium mb-1">{t("Title","Tên sự kiện")}</label>
              <input
                id="cal-ev-title"
                type="text"
                bind:value={eventTitle}
                maxlength={300}
                required
                class="w-full px-2.5 py-1.5 rounded border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950"
              />
            </div>

            <div>
              <label for="event-start" class="block font-medium mb-1">{t("Start","Bắt đầu")}</label>
              <DateTimeField id="event-start" min={parent ? toLocalDateTimeInput(parent.startAt) : ""} max={parent ? toLocalDateTimeInput(parent.endAt) : ""} type="datetime-local" label={t("Start","Bắt đầu")} bind:value={eventStartLocal} required />
            </div>

            <div>
              <label for="event-end" class="block font-medium mb-1">{t("End","Kết thúc")}</label>
              <DateTimeField id="event-end" max={parent ? toLocalDateTimeInput(parent.endAt) : ""} type="datetime-local" label={t("End","Kết thúc")} bind:value={eventEndLocal} min={eventStartLocal} required />
            </div>

            <label class="block">{t("Parent event","Sự kiện cha")}
              <select class="w-full my-1 px-2 py-2 rounded-lg border border-slate-200" bind:value={eventParentId}>
                <option value="">{t("No parent (top-level event)","Không có cha (sự kiện cấp đầu)")}</option>
                {#each orderedEvents(agenda?.events ?? []).filter(canParent) as option (option.id)}
                  <option value={option.id}>{'—'.repeat(depth(option))} {option.title}</option>
                {/each}
              </select>
              <small>{t("Children must stay inside their parent’s start and end. All levels are validated when saved.","Thời gian con phải nằm trong giờ bắt đầu và kết thúc của cha. Tất cả các cấp được kiểm tra khi lưu.")}</small>
            </label>
            {#if !editingEventId && !eventParentId}
              <label class="grid gap-1">{t("Weekly occurrences (including first)","Số lần hằng tuần (gồm lần đầu)")}
                <input type="number" class="px-2 py-1 rounded-lg border border-slate-200" min="1" max="52" step="1" bind:value={repeatWeeks} required />
                <small>{t("Creates separate weekly dates. Edit each occurrence individually.","Tạo các lịch hằng tuần riêng. Có thể sửa từng lần.")}</small>
              </label>
            {/if}
            <label class="flex items-center gap-2 cursor-pointer">
              <input type="checkbox" bind:checked={eventAllDay} class="rounded border-slate-300" />
              {t("All day event","Sự kiện cả ngày")}
            </label>

            <div>
              <label for="cal-ev-project" class="block font-medium mb-1">{t("Project","Dự án")}</label>
              <select
                id="cal-ev-project"
                bind:value={eventProjectId}
                class="w-full px-2.5 py-1.5 rounded border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950"
              >
                <option value="">{t("None","Không có")}</option>
                {#each projects as proj (proj.id)}
                  <option value={proj.id}>{proj.title}</option>
                {/each}
              </select>
            </div>

            <div>
              <label for="cal-ev-task" class="block font-medium mb-1">{t("Linked Task (optional)","Liên kết công việc (tùy chọn)")}</label>
              <select
                id="cal-ev-task"
                bind:value={eventTaskId}
                class="w-full px-2.5 py-1.5 rounded border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950"
              >
                <option value="">{t("None","Không có")}</option>
                {#each tasks as t (t.id)}
                  <option value={t.id}>{t.title}</option>
                {/each}
              </select>
            </div>

            <div>
              <label for="cal-ev-desc" class="block font-medium mb-1">{t("Description","Mô tả")}</label>
              <textarea
                id="cal-ev-desc"
                rows={2}
                bind:value={eventDescription}
                maxlength={2000}
                class="w-full px-2.5 py-1.5 rounded border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950"
              ></textarea>
            </div>

            <button
              type="submit"
              disabled={busy || !eventTitle.trim()}
              class="w-full py-2 rounded-lg bg-blue-600 hover:bg-blue-700 text-white font-semibold disabled:opacity-50"
            >
              {busy ? t("Saving…","Đang lưu…") : editingEventId ? t("Save Event","Lưu sự kiện") : t("Create Event","Tạo sự kiện")}
            </button>
          </form>
        {/if}
      </aside>
    </div>
  {/if}
</div>

{#if showPlannerModal && referencesLoaded}
  <AiPlannerModal
    workspaceId={workspace?.id}
    {tasks}
    defaultCreateCalendarEvents={true}
    onClose={() => (showPlannerModal = false)}
    onApplied={afterPlannerApplied}
  />
{/if}

<style>
.child-action{font-size:12px;padding:7px 10px;margin-block:5px}.event-tree-card{border-left:3px solid var(--accent)!important}.event-level{display:block;color:var(--muted);font-size:10px;font-weight:400}.tree-help,.parent-context{background:var(--tint);padding:12px;border-radius:9px;line-height:1.6;font-size:12px}.parent-context{border:1px solid var(--accent)}
.work-page { min-width: 0; container-type: inline-size; }
.calendar-layout { display: grid; grid-template-columns: minmax(0, 1fr); gap: 20px; align-items: start; }
.page-heading > div { min-width: 0; max-width: 100%; }
#day-agenda { overflow-wrap: anywhere; }
#day-agenda :global(input), #day-agenda :global(select), #day-agenda :global(textarea) { min-width: 0; max-width: 100%; }
@container (min-width: 950px) {
  .calendar-layout { grid-template-columns: minmax(0, 1fr) minmax(290px, 30%); }
}
@container (max-width: 500px) {
  .calendar-layout { gap: 14px; }
  .calendar-layout > section { padding: 10px; }
  .calendar-day { min-height: 64px; padding: 3px; }
  .calendar-cell-events { display: none; }
  .calendar-dot { display: block; }
  .calendar-day-heading { gap: 1px; flex-wrap: wrap; }
  .page-heading { gap: 12px; }
  .page-heading > div:last-child { gap: 6px; }
}
.calendar-dot { pointer-events: none; }
.calendar-day { position: relative; }
.calendar-day-select { position: absolute; inset: 0; width: 100%; height: 100%; border: 0; border-radius: inherit; background: transparent; cursor: pointer; }
.calendar-day-select:focus-visible { outline: 2px solid var(--accent); outline-offset: 2px; }
.calendar-day-heading, .calendar-cell-events { position: relative; pointer-events: none; }
.calendar-cell-events button { position: relative; pointer-events: auto; }
#day-agenda { scroll-margin-top: 80px; }
</style>
