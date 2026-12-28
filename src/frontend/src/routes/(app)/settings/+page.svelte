<script lang="ts">
  import { t, dateLocale } from '#lib/i18n.svelte.js';
  import { searchMemberCandidates, type MemberCandidate } from '#lib/api/memberCandidates.js';
  import AccountSecurity from '#lib/components/AccountSecurity.svelte';
  import AccountProfile from '#lib/components/AccountProfile.svelte';
  import { UserRound, Users, Sparkles, Activity, X } from '@lucide/svelte';
  import { onMount, onDestroy } from 'svelte';
  import { afterNavigate, goto } from '$app/navigation';
  import { page } from '$app/state';
  import { getLoginUrl } from '#lib/api/authApi.js';
  import type {
    WorkspaceDto,
    WorkspaceMemberDto,
    WorkspaceQuotaDto,
    WorkspaceRole,
  } from '#lib/api/types.js';
  import {
    deleteWorkspace,
    getWorkspaceQuota,
    inviteWorkspaceMember,
    listWorkspaceMembers,
    removeWorkspaceMember,
    updateWorkspace,
    updateWorkspaceMemberRole,
    updateWorkspaceQuota,
  } from '#lib/api/workspaceApi.js';
  import AiQuotaStatusPanel from '#lib/components/AiQuotaStatusPanel.svelte';
  import SystemHealthPanel from '#lib/components/SystemHealthPanel.svelte';
  import { workspaceSession } from '#lib/stores/session.svelte.js';

  let settingsDialog: HTMLDialogElement;
  let returnUrl = '/';
  afterNavigate(({ from }) => {
    if (from?.url.origin === page.url.origin && from.url.pathname !== '/settings' && !from.url.pathname.startsWith('/settings/')) {
      returnUrl = `${from.url.pathname}${from.url.search}${from.url.hash}`;
    }
  });
  onMount(() => {
    settingsDialog.showModal();
  });
  function closeSettings(event?: Event) {
    event?.preventDefault();
    void goto(returnUrl);
  }

  let activeTab = $derived<'team' | 'usage' | 'system' | 'account'>(
    page.url.searchParams.get('section') === 'team' ? 'team' : page.url.searchParams.get('section') === 'usage' ? 'usage' : page.url.searchParams.get('section') === 'system' ? 'system' : 'account'
  );

  let selectedWorkspaceId = $state<string | null>(null);
  let members = $state<WorkspaceMemberDto[]>([]);
  let wsQuota = $state<WorkspaceQuotaDto | null>(null);

  let renameInput = $state('');
  let inviteEmail = $state('');
  let candidates = $state<MemberCandidate[]>([]);
  let selectedCandidate = $state<MemberCandidate | null>(null);
  let searching = $state(false);
  let searchError = $state(false);
  let inviteRole = $state<'Editor' | 'Viewer'>('Editor');
  let quotaRequestsInput = $state<number>(500);
  let quotaTokensInput = $state<number>(500000);

  let loadingDetails = $state(false);
  let busy = $state(false);
  let confirmDeleteId = $state<string | null>(null);
  let notice = $state<string | null>(null);
  let error = $state<string | null>(null);

  let selectedWorkspace = $derived<WorkspaceDto | null>(
    workspaceSession.workspaces.find((w) => w.id === selectedWorkspaceId) ??
      workspaceSession.activeWorkspace ??
      null
  );

  function roleLabel(role: string) {
    return role === 'Owner' ? t('Owner', 'Chủ sở hữu') : role === 'Editor' ? t('Editor', 'Người chỉnh sửa') : t('Viewer', 'Người xem');
  }
  $effect(() => {
    const query = inviteEmail.trim();
    const ws = selectedWorkspace;
    let cancelled = false;
    candidates = [];
    searchError = false;
    searching = false;
    if (!query || selectedCandidate || activeTab !== 'team' || !ws || ws.isPersonal || ws.myRole !== 'Owner') return;
    searching = true;
    const timer = setTimeout(async () => {
      try {
        const results = await searchMemberCandidates(ws.id, query);
        if (!cancelled) candidates = results;
      } catch { if (!cancelled) searchError = true; }
      finally { if (!cancelled) searching = false; }
    }, 250);
    return () => { cancelled = true; clearTimeout(timer); };
  });
  $effect(() => { selectedWorkspace?.id; inviteEmail = ''; selectedCandidate = null; });

  let isOwner = $derived(selectedWorkspace?.myRole === 'Owner');

  let requestUsagePct = $derived(
    wsQuota ? Math.min(100, Math.round((wsQuota.dailyRequestsUsed / Math.max(1, wsQuota.dailyRequestsLimit)) * 100)) : 0
  );
  let tokenUsagePct = $derived(
    wsQuota ? Math.min(100, Math.round((wsQuota.dailyTokensUsed / Math.max(1, wsQuota.dailyTokensLimit)) * 100)) : 0
  );

  let detailsRequest = 0;
  onDestroy(() => { detailsRequest += 1; });
  async function loadSelectedWorkspaceDetails(ws: WorkspaceDto | null) {
    const request = ++detailsRequest;
    const userId = workspaceSession.user?.id;
    if (activeTab !== 'team' || !ws || !userId) {
      members = [];
      wsQuota = null;
      loadingDetails = false;
      return;
    }

    loadingDetails = true;
    error = null;
    confirmDeleteId = null;
    renameInput = ws.name;
    members = [];
    wsQuota = null;
    const isCurrent = () => request === detailsRequest && activeTab === 'team'
      && selectedWorkspace?.id === ws.id && workspaceSession.user?.id === userId;
    try {
      const [memberList, quotaSnap] = await Promise.all([
        ws.isPersonal ? Promise.resolve([]) : listWorkspaceMembers(ws.id),
        getWorkspaceQuota(ws.id),
      ]);
      if (!isCurrent()) return;
      members = memberList;
      wsQuota = quotaSnap;
      quotaRequestsInput = quotaSnap.dailyRequestsLimit;
      quotaTokensInput = quotaSnap.dailyTokensLimit;
    } catch (e) {
      if (isCurrent()) error = t('Unable to load team workspace details.', 'Không tải được thông tin không gian nhóm.');
    } finally {
      if (isCurrent()) loadingDetails = false;
    }
  }

  async function handleRenameWorkspace(e: SubmitEvent) {
    e.preventDefault();
    if (!selectedWorkspace || !isOwner) return;
    const trimmed = renameInput.trim();
    if (!trimmed) return;
    busy = true;
    error = null;
    notice = null;
    try {
      const updated = await updateWorkspace(selectedWorkspace.id, trimmed);
      await workspaceSession.refreshWorkspaces(updated.id);
      notice = t(`Renamed workspace to "${updated.name}".`, `Đã đổi tên không gian thành "${updated.name}".`);
    } catch (e) {
      error = t('Failed to rename workspace.', 'Không đổi tên được không gian.');
    } finally {
      busy = false;
    }
  }

  async function handleDeleteWorkspace(ws: WorkspaceDto) {
    if (ws.isPersonal || ws.myRole !== 'Owner') return;
    if (confirmDeleteId !== ws.id) {
      confirmDeleteId = ws.id;
      return;
    }

    busy = true;
    error = null;
    notice = null;
    try {
      await deleteWorkspace(ws.id);
      confirmDeleteId = null;
      selectedWorkspaceId = null;
      await workspaceSession.refreshWorkspaces();
      notice = t(`Deleted team workspace "${ws.name}".`, `Đã xóa không gian nhóm "${ws.name}".`);
    } catch (e) {
      error = t('Failed to delete workspace.', 'Không xóa được không gian.');
    } finally {
      busy = false;
    }
  }

  async function handleInviteMember(e: SubmitEvent) {
    e.preventDefault();
    if (!selectedWorkspace || !isOwner || selectedWorkspace.isPersonal) return;
    const trimmedEmail = selectedCandidate?.email ?? inviteEmail.trim();
    if (!/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(trimmedEmail)) return;
    if (!trimmedEmail) return;
    busy = true;
    error = null;
    notice = null;
    try {
      const added = await inviteWorkspaceMember(selectedWorkspace.id, {
        email: trimmedEmail,
        role: inviteRole,
      });
      inviteEmail = '';
      selectedCandidate = null;
      await Promise.all([
        loadSelectedWorkspaceDetails(selectedWorkspace),
        workspaceSession.refreshWorkspaces(selectedWorkspace.id),
      ]);
      notice = t(`Added ${added.displayName} (${added.email}) as ${added.role}.`, `Đã thêm ${added.displayName} (${added.email}) với vai trò ${roleLabel(added.role)}.`);
    } catch (e) {
      error = t('Failed to invite workspace member.', 'Không mời được thành viên.');
    } finally {
      busy = false;
    }
  }

  async function handleChangeMemberRole(member: WorkspaceMemberDto, nextRole: WorkspaceRole) {
    if (!selectedWorkspace || !isOwner || member.role === nextRole) return;
    busy = true;
    error = null;
    notice = null;
    try {
      const updated = await updateWorkspaceMemberRole(selectedWorkspace.id, member.userId, nextRole);
      members = members.map((m) => (m.userId === member.userId ? updated : m));
      notice = t(`Updated ${updated.displayName} role to ${updated.role}.`, `Đã đổi vai trò của ${updated.displayName} thành ${roleLabel(updated.role)}.`);
    } catch (e) {
      error = t('Failed to update member role.', 'Không cập nhật được vai trò.');
    } finally {
      busy = false;
    }
  }

  async function handleRemoveOrLeave(member: WorkspaceMemberDto) {
    if (!selectedWorkspace) return;
    const isSelf = member.userId === workspaceSession.user?.id;
    busy = true;
    error = null;
    notice = null;
    try {
      await removeWorkspaceMember(selectedWorkspace.id, member.userId);
      if (isSelf) {
        selectedWorkspaceId = null;
        await workspaceSession.refreshWorkspaces();
        notice = t(`Left team workspace "${selectedWorkspace.name}".`, `Đã rời không gian nhóm "${selectedWorkspace.name}".`);
      } else {
        await Promise.all([
          loadSelectedWorkspaceDetails(selectedWorkspace),
          workspaceSession.refreshWorkspaces(selectedWorkspace.id),
        ]);
        notice = t(`Removed ${member.displayName} from workspace.`, `Đã xóa ${member.displayName} khỏi không gian.`);
      }
    } catch (e) {
      error = t('Failed to update workspace membership.', 'Không cập nhật được thành viên.');
    } finally {
      busy = false;
    }
  }

  async function handleUpdateWorkspaceQuota(e: SubmitEvent) {
    e.preventDefault();
    if (!selectedWorkspace || !isOwner) return;
    busy = true;
    error = null;
    notice = null;
    try {
      const updated = await updateWorkspaceQuota(selectedWorkspace.id, {
        dailyRequestsLimit: Math.max(1, Math.trunc(quotaRequestsInput)),
        dailyTokensLimit: Math.max(1, Math.trunc(quotaTokensInput)),
      });
      wsQuota = updated;
      quotaRequestsInput = updated.dailyRequestsLimit;
      quotaTokensInput = updated.dailyTokensLimit;
      notice = t('Updated team workspace daily AI budget limits.', 'Đã cập nhật ngân sách AI hằng ngày.');
    } catch (e) {
      error = t('Failed to update workspace AI quota.', 'Không cập nhật được hạn mức AI.');
    } finally {
      busy = false;
    }
  }

  $effect(() => {
    const ws = selectedWorkspace;
    if (activeTab === 'team' && workspaceSession.user && ws) {
      void loadSelectedWorkspaceDetails(ws);
    } else {
      detailsRequest += 1;
      loadingDetails = false;
      members = [];
      wsQuota = null;
    }
  });
  $effect(() => {
    activeTab;
    notice = null;
    error = null;
    confirmDeleteId = null;
  });
</script>

<dialog bind:this={settingsDialog} class="settings-dialog" aria-label={t("Settings", "Cài đặt")} oncancel={closeSettings}>
<div class="settings-shell">
  <aside class="settings-sidebar">
    <div class="settings-identity">
      <span class="settings-avatar"><UserRound size={25} /></span>
      <div><strong>{workspaceSession.user?.displayName ?? t("Settings", "Cài đặt")}</strong><span>{t("Personal settings", "Cài đặt cá nhân")}</span></div>
    </div>
    <nav aria-label={t("Settings sections", "Các mục cài đặt")}>
      {#each [{ id: 'account', icon: UserRound, label: t("Account", "Tài khoản") }, { id: 'team', icon: Users, label: t("Workspace & people", "Không gian và thành viên") }, { id: 'usage', icon: Sparkles, label: t("AI usage", "Sử dụng AI") }, { id: 'system', icon: Activity, label: t("System", "Hệ thống") }] as tab (tab.id)}
        <a href={`/settings?section=${tab.id}`} aria-current={activeTab === tab.id ? 'page' : undefined}>
          <tab.icon size={19} /><span>{tab.label}</span>
        </a>
      {/each}
    </nav>
  </aside>
  <div class="settings-main">
    <header class="settings-header">
      <h1>{activeTab === 'account' ? t("My account", "Tài khoản của tôi") : activeTab === 'team' ? t("Workspace & people", "Không gian và thành viên") : activeTab === 'usage' ? t("AI usage", "Sử dụng AI") : t("System", "Hệ thống")}</h1>
      <button type="button" onclick={closeSettings} class="settings-close" aria-label={t("Close settings", "Đóng cài đặt")}><X size={22} /></button>
    </header>
    <div class="settings-content space-y-6">
  {#if !workspaceSession.loading && !workspaceSession.user}
    <div class="rounded-xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-8 text-center space-y-3">
      <p class="text-sm text-slate-600 dark:text-slate-300">{t("Sign in to view your daily AI allowance and manage team workspaces.","Đăng nhập để xem hạn mức AI mỗi ngày và quản lý không gian nhóm.")}</p>
      <a
        href={getLoginUrl('/settings')}
        class="inline-block px-4 py-2 rounded-lg bg-blue-600 hover:bg-blue-700 text-white text-sm font-semibold"
      >{t("Sign in with Google","Đăng nhập bằng Google")}</a>
    </div>
  {:else if workspaceSession.user}
    {#if activeTab === 'account'}
      <section class="account-info">
        <h2>{t("Account information", "Thông tin tài khoản")}</h2>
        <dl>
          <div><dt>{t("Account ID", "ID tài khoản")}</dt><dd>{workspaceSession.user.accountId}</dd></div>
          <div><dt>{t("Display name", "Tên hiển thị")}</dt><dd>{workspaceSession.user.displayName}</dd></div>
          <div><dt>{t("Email", "Email")}</dt><dd>{workspaceSession.user.email}</dd></div>
          <div><dt>{t("Phone number", "Số điện thoại")}</dt><dd>{workspaceSession.user.phoneNumber || t("Not provided", "Chưa cung cấp")}</dd></div>
          <div><dt>{t("Account role", "Vai trò tài khoản")}</dt><dd>{workspaceSession.user.isAdmin ? t("Administrator", "Quản trị viên") : t("Member", "Thành viên")}</dd></div>
        </dl>
        <AccountProfile />
      </section>
      <AccountSecurity />
    {:else if activeTab === 'usage'}
      <AiQuotaStatusPanel quota={workspaceSession.quota} onRefresh={() => workspaceSession.refreshQuota()} />
      <p class="text-sm text-slate-500">{t("Workspace owners can adjust shared budgets in Workspace & team.", "Chủ không gian có thể điều chỉnh ngân sách dùng chung trong mục Không gian và thành viên.")}</p>
    {:else if activeTab === 'system'}
      <SystemHealthPanel />
    {/if}
    {#if activeTab === 'team' && notice}
      <div class="p-3 rounded-lg bg-emerald-50 dark:bg-emerald-950/30 border border-emerald-200 dark:border-emerald-900 text-sm text-emerald-800 dark:text-emerald-200">
        {notice}
      </div>
    {/if}

    {#if activeTab === 'team' && error}
      <div class="p-3 rounded-lg bg-red-50 dark:bg-red-950/30 border border-red-200 dark:border-red-900 text-sm text-red-700 dark:text-red-400">
        {error}
      </div>
    {/if}

    {#if activeTab === 'team'}
    <!-- Team Workspaces Console -->
    <section class="rounded-xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-5 shadow-sm space-y-5">
      <div class="flex flex-wrap items-center justify-between gap-3 border-b border-slate-100 dark:border-slate-800 pb-4">
        <div>
          <h2 class="text-base font-semibold">{t("Workspaces & people", "Không gian và thành viên")}</h2>
          <p class="text-sm text-slate-500">{t("Invite people, manage permissions, and set shared budgets.","Mời thành viên, quản lý quyền và đặt ngân sách chung.")}</p>
        </div>

      </div>

      <div class="grid grid-cols-1 lg:grid-cols-12 gap-5">
        <!-- Workspace List -->
        <div class="lg:col-span-4 space-y-2 text-sm">
          <div class="font-semibold text-slate-600 dark:text-slate-300 uppercase tracking-wide text-[11px]">
            {t("Your workspaces", "Không gian của bạn")} ({workspaceSession.workspaces.length})
          </div>
          {#each workspaceSession.workspaces as ws (ws.id)}
            {@const isSelected = selectedWorkspace?.id === ws.id}
            {@const isActive = workspaceSession.activeWorkspace?.id === ws.id}
            <div
              class="p-3 rounded-lg border transition-colors space-y-1.5 {isSelected
                ? 'border-blue-500 bg-blue-50/40 dark:bg-blue-950/20'
                : 'border-slate-200 dark:border-slate-800 bg-slate-50/50 dark:bg-slate-950/30'}"
            >
              <div class="flex items-start justify-between gap-2">
                <button
                  type="button"
                  onclick={() => (selectedWorkspaceId = ws.id)}
                  class="text-left font-semibold text-sm hover:text-blue-600"
                >
                  {ws.name}
                </button>
                <span class="px-1.5 py-0.5 rounded bg-slate-100 dark:bg-slate-800 text-[10px] font-semibold shrink-0">
                  {roleLabel(ws.myRole ?? 'Owner')}
                </span>
              </div>
              <div class="flex items-center justify-between text-[11px] text-slate-500">
                <span>{ws.isPersonal ? t("Personal", "Cá nhân") : t("Team", "Nhóm")}{#if !ws.isPersonal} · {ws.memberCount ?? 1} {t("members", "thành viên")}{/if}</span>
                {#if isActive}
                  <span class="text-emerald-600 dark:text-emerald-400 font-semibold">{t("Active", "Đang dùng")}</span>
                {:else}
                  <button
                    type="button"
                    onclick={() => {
                      workspaceSession.setActiveWorkspace(ws.id);
                      selectedWorkspaceId = ws.id;
                    }}
                    class="text-blue-600 hover:underline font-medium"
                  >{t("Switch here","Chuyển đến đây")}</button>
                {/if}
              </div>
            </div>
          {/each}
        </div>

        <!-- Selected Workspace Details -->
        {#if selectedWorkspace}
          <div class="lg:col-span-8 space-y-5 text-sm">
            <!-- Header & Rename / Delete -->
            <div class="p-4 rounded-lg border border-slate-200 dark:border-slate-800 space-y-3">
              <div class="flex flex-wrap items-center justify-between gap-2">
                <div>
                  <span class="text-[11px] uppercase tracking-wide text-slate-500 font-semibold">
                    {selectedWorkspace.isPersonal ? t("Personal Workspace", "Không gian cá nhân") : t("Team Workspace", "Không gian nhóm")} · {t('Role', 'Vai trò')}: {roleLabel(selectedWorkspace.myRole ?? 'Owner')}
                  </span>
                  <h3 class="text-base font-bold">{selectedWorkspace.name}</h3>
                </div>
                {#if isOwner && !selectedWorkspace.isPersonal}
                  <button
                    type="button"
                    onclick={() => handleDeleteWorkspace(selectedWorkspace)}
                    disabled={busy}
                    class="px-3 py-1.5 rounded-lg border text-sm font-medium {confirmDeleteId === selectedWorkspace.id
                      ? 'bg-red-600 border-red-600 text-white'
                      : 'border-red-300 dark:border-red-900 text-red-600 hover:bg-red-50 dark:hover:bg-red-950/30'}"
                  >
                    {confirmDeleteId === selectedWorkspace.id ? t("Confirm Delete Workspace", "Xác nhận xóa không gian") : t("Delete Workspace", "Xóa không gian")}
                  </button>
                {/if}
              </div>

              {#if isOwner}
                <form onsubmit={handleRenameWorkspace} class="flex flex-wrap gap-2">
                  <input
                    type="text"
                    bind:value={renameInput}
                    maxlength={200}
                    aria-label={t("Workspace name","Tên không gian")}
                    class="flex-1 w-full sm:w-auto min-w-0 px-3 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950"
                    required
                  />
                  <button
                    type="submit"
                    disabled={busy || !renameInput.trim() || renameInput.trim() === selectedWorkspace.name}
                    class="px-3 py-1.5 rounded-lg bg-slate-800 dark:bg-slate-700 text-white font-medium disabled:opacity-50"
                  >{t("Rename","Đổi tên")}</button>
                </form>
              {/if}
            </div>

            <!-- Team AI Quota Card (ADR-010) -->
            <div class="p-4 rounded-lg border border-slate-200 dark:border-slate-800 space-y-3">
              <div class="flex flex-wrap items-center justify-between gap-2">
                <div>
                  <h4 class="font-semibold text-sm">{t("Workspace Daily AI Budget", "Ngân sách AI hằng ngày")}</h4>
                  <p class="text-[11px] text-slate-500">
                    {t(`Shared daily AI cap for "${selectedWorkspace.name}"`, `Hạn mức AI hằng ngày dùng chung của "${selectedWorkspace.name}"`)} ({wsQuota?.usageDateUtc ?? t("UTC today", "Hôm nay theo UTC")}).
                  </p>
                </div>
                {#if wsQuota}
                  <span
                    class="px-2 py-0.5 rounded-full text-[11px] font-medium {wsQuota.aiServiceEnabled
                      ? 'bg-emerald-100 text-emerald-700 dark:bg-emerald-950/60 dark:text-emerald-300'
                      : 'bg-red-100 text-red-700 dark:bg-red-950/60 dark:text-red-300'}"
                  >
                    {wsQuota.aiServiceEnabled ? t("AI Enabled", "AI đã bật") : t("AI disabled", "AI đã tắt")}
                  </span>
                {/if}
              </div>

              {#if wsQuota}
                <div class="grid grid-cols-1 sm:grid-cols-2 gap-3">
                  <div class="space-y-1">
                    <div class="flex justify-between text-[11px]">
                      <span>{t("Requests", "Yêu cầu")}</span>
                      <span class="font-mono">{wsQuota.dailyRequestsUsed} / {wsQuota.dailyRequestsLimit}</span>
                    </div>
                    <div class="h-2 rounded-full bg-slate-200 dark:bg-slate-800 overflow-hidden">
                      <div class="progress-fill" style:--progress={requestUsagePct / 100}></div>
                    </div>
                  </div>
                  <div class="space-y-1">
                    <div class="flex justify-between text-[11px]">
                      <span>{t("Tokens", "Token")}</span>
                      <span class="font-mono">{wsQuota.dailyTokensUsed.toLocaleString(dateLocale())} / {wsQuota.dailyTokensLimit.toLocaleString(dateLocale())}</span>
                    </div>
                    <div class="h-2 rounded-full bg-slate-200 dark:bg-slate-800 overflow-hidden">
                      <div class="progress-fill" style:--progress={tokenUsagePct / 100}></div>
                    </div>
                  </div>
                </div>

                {#if isOwner}
                  <form onsubmit={handleUpdateWorkspaceQuota} class="flex flex-wrap items-end gap-2.5 pt-2 border-t border-slate-100 dark:border-slate-800">
                    <div>
                      <label for="ws-quota-reqs" class="block text-[11px] text-slate-500 mb-1">{t("Daily Request Cap", "Giới hạn yêu cầu mỗi ngày")}</label>
                      <input
                        id="ws-quota-reqs"
                        type="number"
                        min={1}
                        bind:value={quotaRequestsInput}
                        class="w-32 px-2.5 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950 font-mono"
                      />
                    </div>
                    <div>
                      <label for="ws-quota-tokens" class="block text-[11px] text-slate-500 mb-1">{t("Daily Token Cap", "Giới hạn token mỗi ngày")}</label>
                      <input
                        id="ws-quota-tokens"
                        type="number"
                        min={1}
                        bind:value={quotaTokensInput}
                        class="w-40 px-2.5 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950 font-mono"
                      />
                    </div>
                    <button
                      type="submit"
                      disabled={busy}
                      class="px-3.5 py-1.5 rounded-lg bg-blue-600 hover:bg-blue-700 text-white font-semibold disabled:opacity-50"
                    >{t("Save AI Budget","Lưu ngân sách AI")}</button>
                  </form>
                {/if}
              {:else if loadingDetails}
                <p class="text-slate-400">{t("Loading workspace AI budget…", "Đang tải ngân sách AI…")}</p>
              {/if}
            </div>

            {#if !selectedWorkspace.isPersonal}
            <!-- Members List & Invite Form -->
            <div class="p-4 rounded-lg border border-slate-200 dark:border-slate-800 space-y-3">
              <div class="flex items-center justify-between">
                <h4 class="font-semibold text-sm">{t('Members', 'Thành viên')} ({members.length})</h4>
                {#if loadingDetails}
                  <span class="text-[11px] text-slate-400">{t("Refreshing…", "Đang làm mới…")}</span>
                {/if}
              </div>

              {#if isOwner && !selectedWorkspace.isPersonal}
                <form onsubmit={handleInviteMember} class="flex flex-wrap items-center gap-2 pb-3 border-b border-slate-100 dark:border-slate-800">
                  <div class="relative flex-1 min-w-0">
                    <input type="text" onkeydown={(event) => { if (event.key === 'Escape') { inviteEmail = ''; selectedCandidate = null; } }} bind:value={inviteEmail} oninput={() => { selectedCandidate = null; }} maxlength="256" autocomplete="off" placeholder={t('Search name or email', 'Tìm theo tên hoặc email')} aria-label={t('Search members by name or email', 'Tìm thành viên theo tên hoặc email')} class="w-full px-3 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950" required />
                    {#if inviteEmail.trim() && !selectedCandidate}
                      <div class="candidate-list" aria-live="polite">
                        {#if searching}<p>{t('Searching…', 'Đang tìm…')}</p>
                        {:else if searchError}<p>{t('Could not search members.', 'Không tìm được thành viên. Hãy thử lại.')}</p>
                        {:else if !candidates.length}<p>{t('No matching accounts.', 'Không có tài khoản phù hợp.')}</p>{/if}
                        {#each candidates as candidate (candidate.userId)}
                          <button type="button" onclick={() => { selectedCandidate = candidate; inviteEmail = candidate.email; candidates = []; }}><strong>{candidate.displayName}</strong><span>{candidate.email}</span></button>
                        {/each}
                      </div>
                    {/if}
                  </div>
                  <select
                    bind:value={inviteRole}
                    aria-label={t("Member role","Quyền thành viên")}
                    class="px-2.5 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950"
                  >
                    <option value="Editor">{t("Editor","Người chỉnh sửa")}</option>
                    <option value="Viewer">{t("Viewer","Người xem")}</option>
                  </select>
                  <button
                    type="submit"
                    disabled={busy || (!selectedCandidate && !/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(inviteEmail.trim()))}
                    class="px-3.5 py-1.5 rounded-lg bg-emerald-600 hover:bg-emerald-700 text-white font-semibold disabled:opacity-50"
                  >{t("Invite Member","Mời thành viên")}</button>
                </form>
              {/if}

              <div class="divide-y divide-slate-100 dark:divide-slate-800">
                {#each members as member (member.userId)}
                  {@const isPrimaryOwner = member.userId === selectedWorkspace.ownerId}
                  {@const isSelf = member.userId === workspaceSession.user?.id}
                  <div class="py-2.5 flex flex-wrap items-center justify-between gap-2">
                    <div>
                      <div class="font-medium text-slate-800 dark:text-slate-100">
                        {member.displayName}
                        {#if isPrimaryOwner}
                          <span class="ml-1.5 px-1.5 py-0.5 rounded bg-blue-50 dark:bg-blue-950/60 text-blue-700 dark:text-blue-300 text-[10px]">{t("Primary Owner","Chủ sở hữu chính")}</span>
                        {/if}
                        {#if isSelf}
                          <span class="ml-1 text-[10px] text-slate-400">({t('You', 'Bạn')})</span>
                        {/if}
                      </div>
                      <div class="text-[11px] text-slate-500">{member.email}</div>
                    </div>

                    <div class="flex items-center gap-2">
                      {#if isOwner && !isPrimaryOwner}
                        <select
                          value={member.role}
                          disabled={busy}
                          aria-label={t(`Role for ${member.displayName}`, `Vai trò của ${member.displayName}`)}
                          onchange={(e) =>
                            handleChangeMemberRole(member, e.currentTarget.value as 'Editor' | 'Viewer')}
                          class="px-2 py-1 rounded border border-slate-300 dark:border-slate-700 bg-white dark:bg-slate-950"
                        >
                          <option value="Editor">{t("Editor","Người chỉnh sửa")}</option>
                          <option value="Viewer">{t("Viewer","Người xem")}</option>
                        </select>
                      {:else}
                        <span class="px-2 py-0.5 rounded bg-slate-100 dark:bg-slate-800 font-medium">
                          {roleLabel(member.role)}
                        </span>
                      {/if}

                      {#if !isPrimaryOwner && (isOwner || isSelf)}
                        <button
                          type="button"
                          onclick={() => handleRemoveOrLeave(member)}
                          disabled={busy}
                          class="px-2.5 py-1 rounded border border-red-200 dark:border-red-900 text-red-600 hover:bg-red-50 dark:hover:bg-red-950/30 disabled:opacity-50"
                        >
                          {isSelf ? t("Leave", "Rời nhóm") : t("Remove", "Xóa")}
                        </button>
                      {/if}
                    </div>
                  </div>
                {/each}
              </div>
            </div>
            {/if}
          </div>
        {/if}
      </div>
    </section>
    {/if}
  {/if}
    </div>
  </div>
</div>

</dialog>

<style>
  .candidate-list { position: absolute; z-index: 20; top: 100%; width: 100%; max-height: 240px; overflow: auto; background: var(--surface); border: 1px solid var(--line); border-radius: 8px; padding: 4px; }
  .candidate-list button { display: grid; width: 100%; text-align: left; padding: 8px; border-radius: 4px; }
  .candidate-list button:hover, .candidate-list button:focus-visible { background: var(--line); }
  .candidate-list span, .candidate-list p { font-size: 12px; overflow-wrap: anywhere; }
  .settings-dialog { width: 92vw; max-width: 1800px; height: 90dvh; max-height: 90dvh; padding: 0; margin: auto; border: 1px solid var(--line); border-radius: 12px; background: var(--paper); color: var(--ink); overflow: hidden; box-shadow: var(--pop); }
  .settings-dialog::backdrop { background: #0009; backdrop-filter: none; }
  .settings-shell { display: grid; grid-template-columns: 285px minmax(0, 1fr); height: 100%; min-height: 0; border: 1px solid var(--line); border-radius: 12px; overflow: clip; background: var(--paper); box-shadow: 0 8px 32px #00000008; }
  .settings-sidebar { overflow-y: auto; overscroll-behavior: contain; padding: 28px 16px; background: var(--soft); border-right: 1px solid var(--line); }
  .settings-identity { display: flex; gap: 12px; align-items: center; padding: 0 8px 26px; min-width: 0; }
  .settings-identity > div { min-width: 0; }
  .settings-identity strong { display: block; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; font-size: 14px; }
  .settings-identity span:not(.settings-avatar) { display: block; color: var(--muted); font-size: 12px; margin-top: 3px; }
  .settings-avatar { display: grid; place-items: center; flex-shrink: 0; width: 44px; height: 44px; border-radius: 50%; color: var(--accent); background: var(--tint); }
  nav { display: flex; flex-direction: column; gap: 6px; }
  nav a { display: flex; align-items: center; gap: 12px; position: relative; padding: 12px; border-radius: 6px; color: var(--muted); font-size: 13px; font-weight: 500; }
  nav a:hover { background: #80808012; color: var(--ink); }
  nav a[aria-current='page'] { background: var(--tint); color: var(--ink); }
  nav a[aria-current='page']::before { content: ''; position: absolute; left: 0; width: 3px; height: 20px; border-radius: 3px; background: var(--accent); }
  .account-info h2 { font-size: 22px; font-weight: 600; margin-bottom: 20px; }
  .account-info dl > div { display: flex; align-items: baseline; justify-content: space-between; gap: 20px; padding: 20px 0; border-bottom: 1px solid var(--line); font-size: 14px; flex-wrap: wrap; }
  .account-info dt { color: var(--muted); }
  .account-info dd { overflow-wrap: anywhere; font-weight: 500; }
  .settings-main { min-width: 0; min-height: 0; overflow-y: auto; overscroll-behavior: contain; }
  .settings-header { position: sticky; top: 0; z-index: 1; background: var(--paper); border-bottom: 1px solid var(--line); display: flex; align-items: center; justify-content: space-between; gap: 16px; padding: 24px 32px 12px; }
  h1 { font-size: 20px; font-weight: 650; }
  .settings-close { display: grid; place-items: center; width: 36px; height: 36px; border: 1px solid var(--line); border-radius: 50%; color: var(--muted); flex-shrink: 0; }
  .settings-close:hover { color: var(--ink); background: #80808014; }
  .settings-content { padding: 20px 32px 40px; }
  :global([data-theme='dark']) .settings-shell { background: #202020; }
  :global([data-theme='dark']) .settings-sidebar { background: #191919; }
  @media (max-width: 1050px) { .settings-shell { grid-template-columns: 260px minmax(0, 1fr); } .settings-content { padding: 16px 20px 28px; } .settings-header { padding: 20px 20px 8px; } }
  @media (max-width: 700px) { .settings-dialog { width: 96vw; height: 94dvh; max-height: 94dvh; } .settings-shell { grid-template-columns: minmax(0, 1fr); grid-template-rows: auto minmax(0, 1fr); } .settings-sidebar { padding: 16px; border-right: 0; border-bottom: 1px solid var(--line); } .settings-identity { padding-bottom: 16px; } nav { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); } nav a { padding: 10px; gap: 8px; font-size: 12px; } .settings-content { padding: 12px 16px 24px; } .settings-header { padding: 16px 16px 8px; } }
</style>
