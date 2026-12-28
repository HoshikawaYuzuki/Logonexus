<script lang="ts">
  import { t, dateLocale } from '#lib/i18n.svelte.js';
  import { onMount, untrack } from 'svelte';
  import { resolve } from '$app/paths';
  import { goto } from '$app/navigation';
  import { workspaceSession } from '#lib/stores/session.svelte.js';
  import { apiFetch, apiMutate } from '#lib/api/http.js';
  import Bell from '@lucide/svelte/icons/bell';
  import X from '@lucide/svelte/icons/x';
  type Item = {
    id: string;
    taskItemId: string;
    workspaceId: string;
    kind: string;
    message: string;
    createdAt: string;
    readAt?: string | null;
    seenAt?: string | null;
    deduplicationKey: string;
  };
  type Reminder = {id:string; workspaceId:string; title:string; at:string; kind:'event'|'task'};
  let reminders = $state<Reminder[]>([]);
  let visible = $state<Reminder[]>([]);
  let seen = new Set<string>();
  const ownerId = untrack(() => workspaceSession.user?.id);
  let disposed = false;
  let remindersLoading = false;
  const isCurrent = () => !disposed && ownerId === workspaceSession.user?.id;
  const reminderKey = (r:Reminder)=>r.kind+':'+r.id+':'+r.at;
  function dismiss(r:Reminder){ visible=visible.filter(x=>reminderKey(x)!==reminderKey(r));showDue(); }
  function showDue(){
    if (!isCurrent()) return;
    const now=Date.now();reminderNow=now;
    for(const r of reminders){const at=Date.parse(r.at),key=reminderKey(r);
      if(at<=now && at>now-15*60000 && !seen.has(key) && visible.length<4){
        seen.add(key); visible=[...visible,r];
        try{localStorage.setItem('logonexus-reminders-'+workspaceSession.user?.id,JSON.stringify([...seen].slice(-500)));}catch{}
      }
    }
  }
  async function loadReminders(){
    if (!isCurrent() || remindersLoading) return;
    remindersLoading = true;
    try {
      const result = await apiFetch<Reminder[]>('/reminders');
      if (!isCurrent()) return;
      reminders = result;
      showDue();
    } catch {} finally { remindersLoading = false; }
  }
  async function openReminder(r:Reminder){
    if (!isCurrent()) return;
    if(!workspaceSession.workspaces.some(w=>w.id===r.workspaceId))return;
    if(r.workspaceId!==workspaceSession.activeWorkspaceId && !window.dispatchEvent(new Event('logonexus:before-workspace-change',{cancelable:true})))return;
    closeNotifications();workspaceSession.setActiveWorkspace(r.workspaceId);dismiss(r);
    await goto(r.kind==='event'? resolve('/(app)/calendar')+'?eventId='+encodeURIComponent(r.id)+'&at='+encodeURIComponent(r.at):resolve('/(app)/tasks')+'?taskId='+encodeURIComponent(r.id));
  }
  let items = $state<Item[]>([]);
  let error = $state('');
  let loading = $state(false);
  let panel: HTMLDivElement;
  let trigger: HTMLButtonElement;
  let isOpen = $state(false);
  let panelTop = $state(0);
  let panelRight = $state(16);
  let acknowledged = $state<string[]>([]);
  let syncingSeen = false;
  let seenSyncError = $state(false);
  let retrySeen: ReturnType<typeof setTimeout> | undefined;
  // A refresh started before POST finishes may still return an old seenAt.
  const confirmedSeen = new Set<string>();
  let filter = $state<'all' | 'unread'>('all');
  let filteredItems = $derived(items.filter(item => item.kind !== 'Read' && (filter === 'all' || !item.readAt)));
  const notificationKey = (item: Item) => item.deduplicationKey || item.id;
  const storageKey = 'logonexus-notifications-seen-' + ownerId;
  function positionPanel() {
    if (!trigger) return;
    const bounds = trigger.getBoundingClientRect();
    panelTop = Math.min(bounds.bottom + 10, window.innerHeight - 80);
    const width = Math.min(420, window.innerWidth - 24);
    panelRight = Math.min(Math.max(12, window.innerWidth - bounds.right), Math.max(12, window.innerWidth - width - 12));
  }
  function closeNotifications() {
    panel?.hidePopover();
    isOpen = false;
    trigger?.focus({ preventScroll: true });
  }
  function persistAcknowledged() {
    try { localStorage.setItem(storageKey, JSON.stringify(acknowledged)); } catch {}
  }
  async function syncAcknowledged() {
    if (!isCurrent() || syncingSeen) return;
    const keys = items.filter(item => item.kind !== 'Read' && !item.seenAt && !item.readAt
      && acknowledged.includes(notificationKey(item)) && !confirmedSeen.has(notificationKey(item)))
      .map(item => item.deduplicationKey).filter(key => key && key.length <= 128);
    const batch = [...new Set(keys)].slice(0, 100);
    clearTimeout(retrySeen);
    if (!batch.length) {
      seenSyncError = false;
      return;
    }
    syncingSeen = true;
    try {
      await apiMutate('/notifications/seen', 'POST', { jsonBody: { deduplicationKeys: batch } });
      if (!isCurrent()) return;
      for (const key of batch) confirmedSeen.add(key);
      seenSyncError = false;
    } catch {
      if (isCurrent()) {
        seenSyncError = true;
        retrySeen = setTimeout(() => void syncAcknowledged(), 15000);
      }
      return;
    } finally {
      syncingSeen = false;
    }
    // The list may have refreshed with new items while this batch was in flight.
    void syncAcknowledged();
  }
  function acknowledgeNotifications() {
    if (!isCurrent()) return;
    const unseenItems = filteredItems.filter(item => !item.seenAt && !item.readAt);
    acknowledged = [...new Set([...acknowledged, ...unseenItems.map(notificationKey)])].slice(-2000);
    persistAcknowledged();
    void syncAcknowledged();
  }
  function prepareNotifications(event: ToggleEvent) {
    isOpen = event.newState === 'open';
    if (!isOpen) return;
    positionPanel();
    acknowledgeNotifications();
    void load();
    void loadReminders();
  }
  function onPageScroll(event: Event) {
    if (isOpen && !(event.target instanceof Node && panel.contains(event.target))) {
      panel.hidePopover();
      isOpen = false;
    }
  }
  let reminderNow = $state(Date.now());
  let dueAppointments = $derived(reminders.filter(r=>r.kind==="event" && Date.parse(r.at)<=reminderNow && Date.parse(r.at)>reminderNow-15*60000));
  let unread = $derived(items.filter((x) => !x.readAt && !x.seenAt && x.kind !== 'Read' && !acknowledged.includes(notificationKey(x))).length);
  async function load() {
    if (!isCurrent() || loading) return;
    loading = true;
    error = '';
    try {
      const result = await apiFetch<Item[]>('/notifications');
      if (isCurrent()) {
        items = result;
        if (isOpen) acknowledgeNotifications();
        else void syncAcknowledged();
      }
    } catch {
      if (isCurrent()) error = t("Could not load notifications.","Không tải được thông báo.");
    } finally {
      loading = false;
    }
  }
  onMount(() => {
    try {
      const stored: unknown = JSON.parse(localStorage.getItem(storageKey) ?? '[]');
      if (Array.isArray(stored)) acknowledged = stored.filter((key): key is string => typeof key === 'string');
    } catch {}
    window.addEventListener('resize', positionPanel);
    window.addEventListener('scroll', onPageScroll, true);
    try{seen=new Set(JSON.parse(localStorage.getItem('logonexus-reminders-'+workspaceSession.user?.id)??'[]'));}catch{}
    void loadReminders();
    const dueTimer=setInterval(showDue,1000);
    const refreshTimer=setInterval(()=>void loadReminders(),30000);
    const resume=()=>{if(document.visibilityState==='visible'){void loadReminders();void load();}};
    const online = () => { void load(); void syncAcknowledged(); };
    window.addEventListener('online', online);
    document.addEventListener('visibilitychange',resume);
    void load();
    const timer = setInterval(() => void load(), 60000);
    return () => {
      disposed = true;
      clearTimeout(retrySeen);
      clearInterval(timer);
      clearInterval(dueTimer);
      clearInterval(refreshTimer);
      window.removeEventListener('online', online);
      window.removeEventListener('scroll', onPageScroll, true);
      window.removeEventListener('resize', positionPanel);
      document.removeEventListener('visibilitychange', resume);
    };
  });
  async function read(item: Item) {
    if (!isCurrent()) return;
    if (
      item.workspaceId !== workspaceSession.activeWorkspaceId &&
      !window.dispatchEvent(new Event('logonexus:before-workspace-change', { cancelable: true }))
    )
      return;
    if (!workspaceSession.workspaces.some((w) => w.id === item.workspaceId)) {
      error = t("This workspace is no longer available. Refresh your workspaces in Settings.","Không còn quyền truy cập không gian này. Hãy cập nhật trong Cài đặt.");
      return;
    }
    try {
      await apiMutate('/notifications/read', 'POST', { jsonBody: item });
      const current = items.find(row => notificationKey(row) === notificationKey(item));
      if (current && isCurrent()) current.readAt = new Date().toISOString();
    } catch {
      /* Opening the task still works when the read marker cannot be saved. */
    }
    if (!isCurrent()) return;
    closeNotifications();
    workspaceSession.setActiveWorkspace(item.workspaceId);
    await goto(resolve('/(app)/tasks') + '?taskId=' + encodeURIComponent(item.taskItemId));
  }
</script>

<button
  class="icon-btn relative"
  title={t("Notifications","Thông báo")}
  aria-label={t('Notifications','Thông báo') + ', ' + unread + t(' unread',' chưa đọc')}
  bind:this={trigger}
  aria-expanded={isOpen}
  aria-haspopup="dialog"
  popovertarget="notification-popover"
  popovertargetaction="toggle"
  ><Bell size={19} />{#if unread}<span
      class="absolute -top-1 -right-1 bg-[var(--primary)] text-[var(--on-primary)] text-[10px] rounded-full px-1"
      >{unread}</span
    >{/if}</button
>
<div id="notification-popover" bind:this={panel} popover="auto" role="dialog" tabindex="-1"
  onbeforetoggle={prepareNotifications}
  ontoggle={(event) => { if (event.newState === 'open') panel.focus({ preventScroll: true }); }}
  style:max-height={'calc(100dvh - ' + (panelTop + 12) + 'px)'} style:top={panelTop + 'px'} style:right={panelRight + 'px'} aria-label={t("Notifications","Thông báo")} class="notification-panel fluent-acrylic">
  <div class="flex justify-between items-center">
    <h2 class="text-lg font-semibold">{t("Notifications","Thông báo")}</h2>
    <button class="icon-btn" aria-label={t("Close notifications","Đóng thông báo")} onclick={closeNotifications}
      ><X size={18} /></button
    >
  </div>
  <div class="notification-filters" role="group" aria-label={t('Filter notifications','Lọc thông báo')}>
    <button class:active={filter === 'all'} aria-pressed={filter === 'all'} onclick={() => filter = 'all'}>{t('All','Tất cả')}</button>
    <button class:active={filter === 'unread'} aria-pressed={filter === 'unread'} onclick={() => filter = 'unread'}>{t('Unread','Chưa đọc')}</button>
  </div>
  {#if seenSyncError}<p role="status" class="text-sm text-[var(--muted)]">{t('Seen status will sync when the connection returns.', 'Trạng thái đã xem sẽ đồng bộ khi kết nối ổn định.')} <button class="text-[var(--accent)] underline" onclick={() => void syncAcknowledged()}>{t('Retry', 'Thử lại')}</button></p>{/if}
  {#if error}<p role="alert">{error}</p>
    <button class="btn-secondary" onclick={load}>{t("Retry","Thử lại")}</button>{/if}
  {#if loading}<p role="status">{t("Refreshing…","Đang cập nhật…")}</p>{/if}
  {#if dueAppointments.length}<section class="space-y-2 mt-4"><h3 class="font-semibold">{t("Appointments due now","Lịch hẹn đến giờ")}</h3>{#each dueAppointments as r (reminderKey(r))}<button class="block w-full p-3 border border-slate-200 rounded-lg text-left" onclick={()=>openReminder(r)}><strong>{r.title}</strong><time class="block text-xs">{new Date(r.at).toLocaleString(dateLocale())}</time></button>{/each}</section>{/if}
  <div class="space-y-2 mt-4">
    {#each filteredItems as item (item.deduplicationKey)}
      <a
        href={resolve('/(app)/tasks') + '?taskId=' + encodeURIComponent(item.taskItemId)}
        onclick={(event) => {
          event.preventDefault();
          void read(item);
        }}
        class="notification-item" class:unread={!item.readAt}
      >
        {#if !item.readAt}<span class="unread-dot" aria-label={t('Unread','Chưa đọc')}></span>{/if}
        <span class="text-xs text-[var(--accent)]">{({Overdue:t('Overdue','Quá hạn'),DueSoon:t('Due soon','Sắp đến hạn'),Assigned:t('Assigned','Được giao'),Mention:t('Mention','Được nhắc')} as Record<string,string>)[item.kind] ?? item.kind}{item.readAt ? t(' · Read',' · Đã đọc') : ''}</span>
        <p class="break-words">{item.message}</p>
        <time class="text-xs text-slate-500">{new Date(item.createdAt).toLocaleString(dateLocale())}</time>
      </a>
    {:else}<p class="empty-state">{t("You’re all caught up.","Bạn đã xem hết thông báo.")}</p>{/each}
  </div>
</div>

<div class="reminder-stack" aria-live="polite">
{#each visible as r (reminderKey(r))}
<article class="reminder-card surface" role="status">
<div class="reminder-heading"><strong>{r.kind==='event'?t('Appointment now','Đến giờ hẹn'):t('Task due now','Đến hạn công việc')}</strong><button class="icon-btn" aria-label={t('Dismiss reminder','Đóng nhắc hẹn')} onclick={()=>dismiss(r)}><X size={16}/></button></div>
<button class="reminder-open" onclick={()=>openReminder(r)}><b>{r.title}</b><time>{new Date(r.at).toLocaleString(dateLocale())}</time><span>{t('Open details →','Mở chi tiết →')}</span></button>
</article>
{/each}
</div>
<style>.reminder-stack{position:fixed;top:78px;right:24px;z-index:80;display:grid;gap:10px;width:340px}.reminder-card{color:var(--ink);border-radius:12px;padding:14px}.reminder-card{border-left:5px solid var(--accent)}.reminder-heading{display:flex;align-items:center;justify-content:space-between;font-size:13px;color:var(--accent)}.reminder-open{display:grid;gap:8px;text-align:left;width:100%;margin-top:8px;overflow-wrap:anywhere}.reminder-open time,.reminder-open span{font-size:12px;color:var(--muted)}
@media(max-width:480px){.reminder-stack{right:12px;top:72px;width:calc(100vw - 24px)}}
.notification-panel{position:fixed;inset:auto;margin:0;width:min(420px,calc(100vw - 24px));max-height:calc(100dvh - 100px);overflow:auto;padding:20px;border:1px solid var(--line);border-radius:14px;color:var(--ink);background:var(--paper);box-shadow:0 16px 48px #0003;outline:none}
.notification-panel::backdrop{background:transparent;backdrop-filter:none}
.notification-filters{display:flex;gap:6px;margin-top:14px;padding-bottom:12px;border-bottom:1px solid var(--line)}
.notification-filters button{padding:7px 14px;border-radius:6px;color:var(--muted);font-size:13px;font-weight:600}
.notification-filters button:hover{background:var(--soft)}
.notification-filters button.active{color:var(--accent);background:var(--tint)}
.notification-item{position:relative;display:block;padding:12px 28px 12px 12px;border:1px solid var(--line);border-radius:8px;transition:background-color var(--duration-control) var(--ease-control)}
.notification-item.unread{background:var(--soft)}
.notification-item.unread p{font-weight:600}
.notification-item:hover{background:var(--faint)}
.unread-dot{position:absolute;right:12px;top:20px;width:7px;height:7px;border-radius:50%;background:var(--accent)}
.notification-panel :focus-visible{outline:2px solid var(--accent);outline-offset:2px}
</style>
