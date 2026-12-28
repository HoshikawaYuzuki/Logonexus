<script lang="ts">
  import { t, enumLabel, dateLocale, getLanguage, setLanguage } from '#lib/i18n.svelte.js';
  import { onMount, tick } from 'svelte';
  import { MediaQuery } from 'svelte/reactivity';
  import { page, navigating } from '$app/state';
  import { afterNavigate, beforeNavigate } from '$app/navigation';
  import { resolve } from '$app/paths';
  import { resetNavigationData, setNavigationScope, beginNavigation } from '#lib/api/navigationData.js';
  import { createWorkspace } from '#lib/api/workspaceApi.js';
  import ShieldCheck from '@lucide/svelte/icons/shield-check';
  import NotificationCenter from '#lib/components/NotificationCenter.svelte';
  import WorkspacePresence from '#lib/components/WorkspacePresence.svelte';
  import GlobalSearchBar from '#lib/components/GlobalSearchBar.svelte';
  import { workspaceSession as session } from '#lib/stores/session.svelte.js';
  import LayoutDashboard from '@lucide/svelte/icons/layout-dashboard';
  import SquareCheckBig from '@lucide/svelte/icons/square-check-big';
  import CalendarDays from '@lucide/svelte/icons/calendar-days';
  import NotebookPen from '@lucide/svelte/icons/notebook-pen';
  import Files from '@lucide/svelte/icons/files';
  import Sparkles from '@lucide/svelte/icons/sparkles';
  import Settings from '@lucide/svelte/icons/settings';
  import PanelLeft from '@lucide/svelte/icons/panel-left';
  import Layers from '@lucide/svelte/icons/layers';
  import LogOut from '@lucide/svelte/icons/log-out';
  import ChevronsUpDown from '@lucide/svelte/icons/chevrons-up-down';
  import Sun from '@lucide/svelte/icons/sun';
  import Moon from '@lucide/svelte/icons/moon';
  import Plus from '@lucide/svelte/icons/plus';
  import X from '@lucide/svelte/icons/x';
  import CircleHelp from '@lucide/svelte/icons/circle-question-mark';
  import FileUp from '@lucide/svelte/icons/file-up';

  let { children } = $props();
  $effect(() => { setNavigationScope(session.user?.id ?? '', session.activeWorkspaceId ?? ''); });
  beforeNavigate(({ to, from, willUnload }) => {
    if (!willUnload && to && to.url.pathname !== from?.url.pathname && session.user && session.activeWorkspaceId && !session.loading)
      queueMicrotask(() => {
        if (navigating.to?.url.href === to.url.href && session.user && session.activeWorkspaceId)
          beginNavigation(to.url, session.user.id, session.activeWorkspaceId);
      });
  });
  onMount(() => {
    const expireSession = () => {
      resetNavigationData();
      session.expire();
      window.location.replace('/login');
    };
    const restorePage = (event: PageTransitionEvent) => { if (event.persisted) window.location.reload(); };
    const receiveLogout = (event: StorageEvent) => { if (event.key === 'logonexus.logout') expireSession(); };
    window.addEventListener('storage', receiveLogout);
    window.addEventListener('logonexus:session-expired', expireSession);
    window.addEventListener('pageshow', restorePage);
    return () => {
      window.removeEventListener('storage', receiveLogout);
      window.removeEventListener('logonexus:session-expired', expireSession);
      window.removeEventListener('pageshow', restorePage);
    };
  });

  let nav = $derived([
    {
      path: '/',
      name: t("Overview", "Tổng quan"),
      icon: LayoutDashboard,
      intro: t("See tasks, meetings and notes in one place.", "Xem công việc, cuộc họp và ghi chú cùng một nơi.")
    },
    {
      path: '/tasks',
      name: t("Tasks", "Công việc"),
      icon: SquareCheckBig,
      intro: t("Organize work by project, move tasks across the board and share checklists with your team.", "Tổ chức công việc theo dự án, chuyển trạng thái và chia sẻ danh sách kiểm tra với nhóm.")
    },
    {
      path: '/calendar',
      name: t("Calendar", "Lịch"),
      icon: CalendarDays,
      intro: t("See deadlines beside your events and make time for unfinished tasks.", "Xem hạn công việc cùng sự kiện và sắp xếp thời gian hoàn thành.")
    },
    {
      path: '/notes',
      name: t("Notes", "Ghi chú"),
      icon: NotebookPen,
      intro: t("Write in Markdown, pin important notes and turn decisions into tasks.", "Viết Markdown, ghim ghi chú quan trọng và tạo công việc từ quyết định.")
    },
    {
      path: '/documents',
      name: t("Documents", "Tài liệu"),
      icon: Files,
      intro: t("Add files, review extracted information and trace it back to the original source.", "Thêm tệp, xem thông tin được trích xuất và truy nguyên nguồn.")
    },
    {
      path: '/assistant',
      name: t("AI Assistant", "Trợ lý AI"),
      icon: Sparkles,
      intro: t("Ask questions about your files, check citations or draft a schedule for review.", "Hỏi về tài liệu, kiểm tra trích dẫn hoặc lập lịch nháp để duyệt.")
    },
    {
      path: '/settings',
      name: t("Settings", "Cài đặt"),
      icon: Settings,
      intro: t("Manage workspaces, people, access and AI usage.", "Quản lý không gian, thành viên, quyền và mức dùng AI.")
    },
    {
      path: '/admin',
      name: t("Administration", "Quản trị"),
      icon: ShieldCheck,
      intro: t("Review accounts and manage access to AI.", "Xem tài khoản và quản lý quyền AI.")
    }
  ] as const);
  let current = $derived(
    nav.find((item) => item.path === page.url.pathname.replace(/\/$/, '')) ?? nav[0]
  );
  let actions = $derived([
    { path: '/tasks', label: t("New task", "Tạo công việc"), icon: SquareCheckBig },
    { path: '/calendar', label: t("New event", "Tạo sự kiện"), icon: CalendarDays },
    { path: '/notes', label: t("New note", "Tạo ghi chú"), icon: NotebookPen },
    { path: '/documents', label: t("Upload files", "Tải tệp lên"), icon: FileUp }
  ] as const);
  let createMenu = $state<HTMLDialogElement>(null!);
  let help = $state<HTMLDialogElement>(null!);
  let jump = $state<HTMLDialogElement>(null!);
  $effect(() => {
    if (!session.loading && !session.user) window.location.replace('/login');
  });
  let query = $state('');
  const narrow = new MediaQuery('(max-width: 1023px)');
  let drawer = $state<HTMLDialogElement>();
  let collapsed = $state(false);
  let dark = $state(false);
  let accountMenu = $state<HTMLDetailsElement>();
  let workspaceMenu = $state<HTMLDetailsElement>();
  let newTeamDialog = $state<HTMLDialogElement>(null!);
  let newTeamName = $state('');
  let creatingTeam = $state(false);
  let teamError = $state('');
  async function createTeam(event: SubmitEvent) {
    event.preventDefault();
    if (creatingTeam || !newTeamName.trim()) return;
    if (!window.dispatchEvent(new Event('logonexus:before-workspace-change', { cancelable: true }))) return;
    creatingTeam = true;
    teamError = '';
    try {
      const created = await createWorkspace(newTeamName.trim());
      await session.refreshWorkspaces(created.id);
      newTeamName = '';
      newTeamDialog.close();
      drawer?.close();
    } catch (error) {
      teamError = error instanceof Error ? error.message : t('Could not create workspace.', 'Không thể tạo không gian nhóm.');
    } finally { creatingTeam = false; }
  }
  let signOutError = $state(false);
  let signingOut = $state(false);
  let jumpField = $state<HTMLInputElement>(null!);
  const initials = (s: string) =>
    s
      .trim()
      .split(/\s+/)
      .slice(0, 2)
      .map((w) => w[0])
      .join('')
      .toUpperCase();
  function setTheme(value: boolean) {
    dark = value;
    document.documentElement.dataset.theme = value ? 'dark' : 'light';
    try {
      localStorage.setItem('logonexus.theme', dark ? 'dark' : 'light');
    } catch {
      /* Storage can be disabled. */
    }
  }
  onMount(() => {
    try {
      setTheme(localStorage.getItem('logonexus.theme') === 'dark');
    } catch {
      /* Use light. */
    }
    void session.load();
  });
  afterNavigate(() => {
    if (accountMenu) accountMenu.open = false;
    if (workspaceMenu) workspaceMenu.open = false;
    drawer?.close();
    jump?.close();
    createMenu?.close();
    help?.close();
  });
  async function signOut() {
    if (!window.dispatchEvent(new Event('logonexus:before-workspace-change', { cancelable: true })))
      return;
    signingOut = true;
    signOutError = false;
    try {
      resetNavigationData();
      await session.signOut();
      try { localStorage.setItem('logonexus.logout', crypto.randomUUID()); } catch { /* Storage may be disabled. */ }
      window.location.replace('/login');
    } catch {
      signOutError = true;
    } finally {
      signingOut = false;
    }
  }
  function switchWorkspace(id: string) {
    if (!window.dispatchEvent(new Event('logonexus:before-workspace-change', { cancelable: true }))) return;
    resetNavigationData();
    session.setActiveWorkspace(id);
    drawer?.close();
    if (workspaceMenu) workspaceMenu.open = false;
  }
  async function openJump() {
    query = '';
    jump.showModal();
    await tick();
    jumpField.focus();
  }
  function closeMenus(event: MouseEvent) {
    if (!(event.target instanceof Node)) return;
    if (accountMenu && !accountMenu.contains(event.target)) accountMenu.open = false;
    if (workspaceMenu && !workspaceMenu.contains(event.target)) workspaceMenu.open = false;
  }
  function keydown(event: KeyboardEvent) {
    if (event.key === 'Escape') {
      if (accountMenu) accountMenu.open = false;
      if (workspaceMenu) workspaceMenu.open = false;
    }
    if (
      session.user &&
      (event.metaKey || event.ctrlKey) &&
      event.key.toLowerCase() === 'k' &&
      !document.querySelector('dialog[open]')
    ) {
      event.preventDefault();
      void openJump();
    }
  }
</script>

<svelte:head><title>{current.name} · Logonexus</title></svelte:head>
<svelte:window onkeydown={keydown} onclick={closeMenus} />
{#if session.user}
<a class="skip" href="#main">{t("Skip to content", "Đến nội dung")}</a>



{#snippet sidebar()}
  <div class="brand-row">
    <a class="brand" href={resolve('/(app)')} aria-label={t("Logonexus home", "Trang chủ Logonexus")}>
      <img class="brand-light" width="196" height="51" src="/logonexus.svg" alt="Logonexus" />
      <img class="brand-dark" width="196" height="51" src="/logonexus-dark.svg" alt="Logonexus" />
    </a>
  </div>
  {#if session.user}
    <details class="workspace-menu" bind:this={workspaceMenu}>
      <summary class="workspace">
        <span class="tile"><Layers size={18} /></span>
        <div><strong>{session.activeWorkspace?.name ?? t('Workspace', 'Không gian làm việc')}</strong><small>{enumLabel(session.activeRole)}</small></div>
        <ChevronsUpDown size={15} />
      </summary>
      <div class="workspace-options surface">
        {#each session.workspaces as ws (ws.id)}
          <button class="nav-link" aria-current={ws.id === session.activeWorkspaceId ? 'true' : undefined} onclick={() => switchWorkspace(ws.id)}>{ws.name}</button>
        {/each}
        <button class="nav-link new-team" onclick={() => { if (workspaceMenu) workspaceMenu.open = false; teamError = ''; newTeamDialog.showModal(); }}><Plus size={17} />{t('Create team workspace', 'Tạo không gian nhóm')}</button>
      </div>
    </details>
  {/if}
  <nav aria-label={t("Main", "Điều hướng chính")}>
    {#each nav.slice(0, 6) as item, index (item.path)}
      {#if index === 0 || index === 3}<p class="group-title">
          {index === 0 ? t("Workspace", "Không gian làm việc") : t("Knowledge", "Tri thức")}
        </p>{/if}
      <a
        href={resolve(item.path === '/' ? '/(app)' : `/(app)${item.path}`)}
        aria-current={current.path === item.path ? 'page' : undefined}
        class="nav-link"><item.icon size={19} />{item.name}</a
      >
    {/each}
    {#if session.user?.isAdmin}<a
        class="nav-link"
        href={resolve('/(app)/admin')}
        aria-current={current.path === '/admin' ? 'page' : undefined}
        ><ShieldCheck size={19} />{t("Administration", "Quản trị")}</a
      >{/if}
  </nav>
  <div class="side-foot">
    {#if session.user && session.quota}
      {@const q = session.quota}
      <a href={resolve('/(app)/settings') + '?section=usage'} class="quota">
        <div><span>{t("AI requests today", "Lượt AI hôm nay")}</span><b>{q.dailyRequestsUsed} / {q.dailyRequestsLimit}</b></div>
        <progress
          aria-label={t("Daily AI requests", "Yêu cầu AI hằng ngày")}
          max={Math.max(1, q.dailyRequestsLimit)}
          value={q.dailyRequestsUsed}
        ></progress>
      </a>
    {/if}
    <button class="nav-link" onclick={() => help.showModal()}
      ><CircleHelp size={19} />{t("Help & shortcuts", "Trợ giúp và phím tắt")}</button
    >

  </div>
{/snippet}

<div class="shell fluent-mica" class:collapsed={collapsed || narrow.current}>
  {#if narrow.current}
    <dialog class="drawer" bind:this={drawer} aria-label={t('Navigation', 'Điều hướng')}>
      <div class="rail">{@render sidebar()}</div>
      <button class="icon-btn drawer-close" aria-label={t('Close', 'Đóng')} onclick={() => drawer?.close()}><X size={18} /></button>
    </dialog>
  {:else if !collapsed}
    <aside class="rail">{@render sidebar()}</aside>
  {/if}

  <div class="body">
    <header>
      <button class="btn-secondary" aria-label={t("Change language", "Đổi ngôn ngữ")} onclick={() => setLanguage(getLanguage() === "vi" ? "en" : "vi")}>{getLanguage() === "vi" ? "VI · EN" : "EN · VI"}</button>
      <button
        class="icon-btn sidebar-toggle"
        title={t("Toggle sidebar","Ẩn/hiện thanh bên")}
        aria-label={t("Toggle sidebar","Ẩn/hiện thanh bên")}
        aria-expanded={narrow.current ? undefined : !collapsed}
        onclick={() => narrow.current ? drawer?.showModal() : (collapsed = !collapsed)}><PanelLeft size={18} /></button
      >
      <span class="divider"></span><span class="crumb">{current.name}</span>
      <div class="head-actions">
        {#if session.user}
          {#if session.activeWorkspace && !session.activeWorkspace.isPersonal}
            {#key session.user.id + "/" + session.activeWorkspace.id}<WorkspacePresence workspaceId={session.activeWorkspace.id} />{/key}
          {/if}
          <div class="search">
            {#key session.user.id + '/' + session.activeWorkspaceId}<GlobalSearchBar
                workspaceId={session.activeWorkspace?.id ?? null}
              />{/key}
          </div>
        {/if}
        <button
          class="icon-btn"
          onclick={() => setTheme(!dark)}
          title={dark ? t("Light mode", "Giao diện sáng") : t("Dark mode", "Giao diện tối")}
          aria-label={dark ? t("Switch to light mode", "Chuyển giao diện sáng") : t("Switch to dark mode", "Chuyển giao diện tối")}
        >
          {#if dark}<Sun size={19} />{:else}<Moon size={18} />{/if}
        </button>
        {#if session.user}
          {#if session.canWriteActiveWorkspace}
            <button class="btn-primary create" aria-label={t("Create", "Tạo mới")} onclick={() => createMenu.showModal()}
              ><Plus size={17} /><span>{t("Create", "Tạo mới")}</span></button
            >
          {/if}
          {#key session.user.id}<NotificationCenter />{/key}
          <details class="account-menu" bind:this={accountMenu}>
            <summary class="account-trigger" aria-label={t('User menu', 'Menu người dùng')}>
              <span class="tile">{initials(session.user.displayName || session.user.email)}</span>
              <strong>{session.user.displayName || session.user.email}</strong><ChevronsUpDown size={14} />
            </summary>
            <div class="account-options surface">
              <div class="account-info"><strong>{session.user.displayName}</strong><small>{session.user.email}</small></div>
              <a class="nav-link" href={resolve('/(app)/settings') + '?section=account'}><Settings size={17} />{t('Settings', 'Cài đặt')}</a>
              <button class="nav-link" disabled={signingOut} onclick={signOut}><LogOut size={17} />{t('Sign out', 'Đăng xuất')}</button>
            </div>
          </details>
        {/if}
      </div>
    </header>
    <main id="main" tabindex="-1">
      {#if signOutError}<p role="alert" class="mb-4 text-red-600">{t("Sign out failed. Please try again.","Đăng xuất thất bại. Vui lòng thử lại.")}</p>{/if}
      {#key session.user?.id + '/' + (current.path === '/settings' ? 'settings' : session.activeWorkspaceId)}
        {@render children()}
      {/key}
    </main>
  </div>
</div>
<dialog class="fluent-acrylic" bind:this={jump} aria-label={t("Go to page", "Đến trang")}>
  <div class="dialog-head">
    <h2>{t("Go to page", "Đến trang")}</h2>
    <button class="icon-btn" aria-label={t("Close", "Đóng")} onclick={() => jump.close()}><X size={18} /></button>
  </div>
  <input
    type="search"
    class="w-full mb-3"
    aria-label={t("Filter pages", "Lọc trang")}
    placeholder={t("Find a page…", "Tìm trang…")}
    bind:value={query}
    bind:this={jumpField}
  />
  {#each nav.filter((n) => n.path !== '/admin' && n.name
        .toLowerCase()
        .includes(query.trim().toLowerCase())) as item (item.path)}
    <a href={resolve(item.path === '/' ? '/(app)' : `/(app)${item.path}`)} onclick={() => jump.close()} class="nav-link"
      ><item.icon size={18} />{item.name}</a
    >
  {:else}<p class="empty-state">{t("No pages found.", "Không tìm thấy trang.")}</p>{/each}
</dialog>

<dialog class="fluent-acrylic" bind:this={createMenu} aria-label={t("Create", "Tạo mới")}>
  <div class="dialog-head">
    <h2>{t("Create", "Tạo mới")}</h2>
    <button class="icon-btn" aria-label={t("Close", "Đóng")} onclick={() => createMenu.close()}
      ><X size={18} /></button
    >
  </div>
  {#each actions as a (a.path)}<a
      class="nav-link"
      href={resolve(`/(app)${a.path}`) + (a.path === '/documents' ? '?upload=1' : '?new=1')}
      onclick={() => createMenu.close()}><a.icon size={19} />{a.label}</a
    >{/each}
</dialog>
<dialog bind:this={newTeamDialog} aria-label={t('Create team workspace', 'Tạo không gian nhóm')}>
  <div class="dialog-head"><h2>{t('Create team workspace', 'Tạo không gian nhóm')}</h2><button class="icon-btn" aria-label={t('Close', 'Đóng')} onclick={() => newTeamDialog.close()}><X size={18} /></button></div>
  <form onsubmit={createTeam} class="team-form">
    <label for="team-name">{t('Workspace name', 'Tên không gian nhóm')}</label>
    <input id="team-name" class="field" bind:value={newTeamName} required maxlength={200} disabled={creatingTeam} />
    {#if teamError}<p role="alert">{teamError}</p>{/if}
    <button class="btn-primary" disabled={creatingTeam || !newTeamName.trim()}>{creatingTeam ? t('Creating…', 'Đang tạo…') : t('Create workspace', 'Tạo không gian')}</button>
  </form>
</dialog>
<dialog bind:this={help} aria-label={t("Help and shortcuts", "Trợ giúp và phím tắt")}>
  <div class="dialog-head">
    <h2>{t("Help & shortcuts", "Trợ giúp và phím tắt")}</h2>
    <button class="icon-btn" aria-label={t("Close", "Đóng")} onclick={() => help.close()}><X size={18} /></button>
  </div>
  <p>
    <kbd>Ctrl</kbd> / <kbd>⌘</kbd> + <kbd>K</kbd>
    {session.user ? t("Search workspace", "Tìm trong không gian") : t("Find a page", "Tìm trang")}
  </p>
  <p class="my-3"><kbd>Esc</kbd>{t("Close a dialog","Đóng hộp thoại")}</p>
  <p>
    {t("Use Tasks to create projects and organize work. Open a note to turn it into a task. In Documents, choose a file to review its sources, knowledge and jobs.", "Dùng Công việc để tạo dự án và tổ chức công việc. Mở ghi chú để chuyển thành công việc. Trong Tài liệu, chọn tệp để xem nguồn, kiến thức và tiến trình xử lý.")}
  </p>
  <p class="mt-3">{t("Workspace owners manage members in Settings. Viewers have read-only access.", "Chủ không gian quản lý thành viên trong Cài đặt. Người xem chỉ có quyền đọc.")}</p>
</dialog>

{:else}
  <main class="empty-state" aria-busy="true" role="status">{t("Checking session…", "Đang kiểm tra phiên…")}</main>
{/if}

<style>
  .shell {
    display: grid;
    grid-template-columns: 244px minmax(0, 1fr);
    min-height: 100dvh;
  }
  .shell.collapsed {
    grid-template-columns: minmax(0, 1fr);
  }
  .drawer {
    margin: 0;
    width: min(280px, 96vw);
    height: 100dvh;
    max-height: 100dvh;
    padding: 0;
    border: 0;
    border-radius: 0 12px 12px 0;
    background: var(--paper);
  }
  .drawer-close { position: absolute; top: 8px; right: 6px; }
  .drawer .brand-row { padding-right: 34px; }
  .rail {
    display: flex;
    flex-direction: column;
    gap: 5px;
    background: transparent;
    height: 100dvh;
    overflow: auto;
    padding: 0 16px 18px;
    position: sticky;
    top: 0;
    border-right: 1px solid color-mix(in srgb, var(--line) 65%, transparent);
  }
  .brand-row,
  .brand,
  .nav-link,
  .workspace,
  .head-actions,
  header,
  .dialog-head {
    display: flex;
    align-items: center;
  }
  .brand-row {
    height: 62px;
    flex-shrink: 0;
    justify-content: space-between;
    padding: 0 9px;
  }
  .brand {
    max-width: 100%;
    border-radius: 6px;
    padding: 5px 7px;
  }
  .brand img {
    display: block;
    width: 196px;
    max-width: 100%;
    height: auto;
  }
  .brand .brand-dark { display: none; }
  :global(html[data-theme='dark']) .brand .brand-light { display: none; }
  :global(html[data-theme='dark']) .brand .brand-dark { display: block; }
  .workspace {
    gap: 10px;
    padding: 10px;
    position: relative;
    border: 1px solid var(--line);
    border-radius: 8px;
    background: color-mix(in srgb, var(--paper) 55%, transparent);
    box-shadow: 0 1px 2px rgb(0 0 0 / 3%);
  }
  .workspace:focus-within {
    outline: 2px solid var(--accent);
  }
  .workspace div {
    flex: 1;
    min-width: 0;
  }
  .workspace strong,
  small {
    display: block;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
    font-size: 13px;
    font-weight: 600;
  }
  small {
    font-size: 11px;
    color: var(--muted);
    font-weight: 450;
  }
  .tile {
    display: grid;
    place-items: center;
    width: 32px;
    height: 32px;
    background: var(--tint);
    color: var(--accent);
    border-radius: 9px;
    font-size: 12px;
    font-weight: 650;
  }
  .group-title {
    font-size: 12px;
    letter-spacing: 0;
    font-weight: 600;
    color: var(--muted);
    margin: 14px 12px 6px;
  }
  .nav-link {
    position: relative;
    gap: 12px;
    border-radius: 6px;
    color: var(--muted);
    font-size: 14px;
    font-weight: 510;
    width: 100%;
    padding: 0 13px;
    min-height: 37px;
    margin: 3px 0;
  }
  .nav-link:hover,
  .workspace:hover,
  .quota:hover {
    background: var(--soft);
    color: var(--ink);
  }
  .nav-link[aria-current] {
    background: var(--primary-container);
    color: var(--on-primary-container);
    font-weight: 600;
  }
  .nav-link[aria-current]::before {
    content: "";
    position: absolute;
    left: 0;
    top: 12px;
    bottom: 12px;
    width: 3px;
    border-radius: 3px;
    background: var(--accent);
  }
  .side-foot {
    margin-top: auto;
    padding-top: 10px;
  }
  .quota {
    display: block;
    border-radius: 10px;
    margin-bottom: 14px;
    font-size: 11px;
    padding: 12px;
    color: var(--muted);
  }
  .quota div,
  .dialog-head {
    display: flex;
    justify-content: space-between;
  }
  progress {
    appearance: none;
    height: 5px;
    width: 100%;
    border: 0;
    background: var(--line);
    border-radius: 8px;
    overflow: hidden;
    margin-top: 10px;
  }
  progress::-webkit-progress-bar {
    background: var(--line);
  }
  progress::-webkit-progress-value {
    background: var(--accent);
  }
  header {
    background: transparent;
    height: 68px;
    padding: 0 clamp(16px, 2.6vw, 48px);
    gap: 13px;
    border-bottom: 1px solid color-mix(in srgb, var(--line) 65%, transparent);
  }
  .divider {
    height: 18px;
    width: 1px;
    background: var(--line);
  }
  .crumb {
    font-weight: 600;
    font-size: 15px;
  }
  .head-actions {
    margin-left: auto;
    gap: 10px;
    min-width: 0;
  }
  .search {
    width: clamp(270px, 24vw, 380px);
  }
  kbd {
    border-radius: 5px;
    font: inherit;
    font-size: 11px;
    background: var(--paper);
    border: 1px solid var(--line);
    padding: 2px 5px;
  }
  .body {
    min-width: 0;
    background: var(--canvas);
    border-radius: 12px 0 0 0;
    border-left: 1px solid var(--line);
    margin-top: 8px;
  }
  main {
    width: 100%;
    max-width: 1560px;
    margin-inline: auto;
    padding: clamp(18px, 2.3vw, 40px) clamp(16px, 2.6vw, 48px) 48px;
  }
  main:focus {
    outline: none;
  }
  .dialog-head {
    margin-bottom: 16px;
  }
  dialog h2 {
    font-size: 20px;
    font-weight: 650;
  }
  dialog p {
    color: var(--muted);
    line-height: 1.7;
  }
  .skip {
    position: fixed;
    left: 12px;
    top: 8px;
    z-index: 1000;
    background: var(--paper);
    padding: 10px;
    transform: translateY(-200%);
  }
  .skip:focus {
    transform: none;
  }
  @keyframes spin {
  to {
      transform: rotate(360deg);
    }
  }
  @media (max-width: 1280px) {
  header { gap: 9px; padding-inline: 16px; }
  .head-actions { gap: 7px; }
  .search { width: clamp(120px, 15vw, 200px); }
  .divider { display: none; }
  .crumb { max-width: 115px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  }
  summary { list-style: none; cursor: pointer; }
  summary::-webkit-details-marker { display: none; }
  .workspace-menu,
  .account-menu { position: relative; }
  .workspace-options,
  .account-options { position: absolute; z-index: 60; padding: 6px; box-shadow: 0 12px 32px #0003; }
  .workspace-options { left: 0; right: 0; top: calc(100% + 5px); max-height: min(45dvh, 360px); overflow-y: auto; }
  .workspace-options .nav-link { white-space: normal; overflow-wrap: anywhere; text-align: left; }
  .new-team { border-top: 1px solid var(--line); border-radius: 0; color: var(--accent); }
  .account-trigger { display: flex; align-items: center; gap: 8px; border-radius: 6px; padding: 4px; }
  .account-trigger:hover { background: var(--soft); }
  .account-trigger strong { max-width: 140px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; font-size: 13px; }
  .account-options { top: calc(100% + 10px); right: 0; width: min(290px, calc(100vw - 24px)); }
  .account-info { padding: 10px; border-bottom: 1px solid var(--line); overflow-wrap: anywhere; }
  .account-info small { white-space: normal; }
  .team-form { display: grid; gap: 14px; }
  .team-form input {
    width: 100%;
    min-width: 0;
    padding: 9px 12px;
    background: var(--paper);
    border: 1px solid var(--control-edge);
    border-radius: 6px;
  }
  @media (max-height: 760px) {
  .rail { gap: 3px; padding-bottom: 8px; }
  .brand-row { height: 54px; }
  .group-title { margin-top: 8px; }
  .nav-link { min-height: 33px; margin-block: 1px; }
  .side-foot { padding-top: 5px; }
  .quota { margin-bottom: 3px; padding: 8px; }
  }
  @media (max-height: 550px) {
  .group-title { display: none; }
  .workspace { padding-block: 5px; }
  .rail .nav-link { min-height: 30px; }
  .quota { padding-block: 3px; }
  }
  @media (max-height: 455px) {
  .rail nav { display: grid; grid-template-columns: 1fr 1fr; }
  .rail nav .nav-link { font-size: 12px; padding-inline: 4px; gap: 5px; }
  .rail .brand img { width: 134px; }
  .brand-row { height: 42px; }
  }
  @media (max-width: 1150px) {
  .account-trigger strong { display: none; } }
  @media (max-width: 1023px) {
  main { overflow-x: auto; }
  .sidebar-toggle { order: -1; }
  .body { margin-top: 0; border: 0; }
  }
  @media (max-width: 700px) {
  .create span,
  .crumb { display: none; }
  .create,
  .search { width: 36px; padding: 0; justify-content: center; }
  }
  @media (max-width: 600px) {
  header { padding-inline: 8px; gap: 5px; }
  .head-actions { gap: 4px; }
  header .btn-secondary { padding-inline: 7px; }
  .crumb,
  .divider { display: none; }
  .account-trigger { gap: 2px; }
  .account-trigger .tile { width: 28px; height: 28px; }
  }
</style>
