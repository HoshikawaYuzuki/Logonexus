<script lang="ts">
  import { onMount } from 'svelte';
  import { resolve } from '$app/paths';
  import { t, enumLabel } from '#lib/i18n.svelte.js';
  import { heartbeat, type OnlineMember } from '#lib/api/presenceApi.js';
  import Users from '@lucide/svelte/icons/users';
  import X from '@lucide/svelte/icons/x';
  let { workspaceId }: { workspaceId: string } = $props();
  let members = $state<OnlineMember[]>([]);
  let error = $state(false);
  let loading = $state(true);
  let query = $state('');
  let filtered = $derived(members.filter(member => (member.displayName + ' ' + member.email).toLocaleLowerCase().includes(query.trim().toLocaleLowerCase())));
  let dialog: HTMLDialogElement;
  const initials = (name: string) => name.trim().split(/\s+/).slice(-2).map(part => part[0]).join('').toUpperCase();
  onMount(() => {
    let disposed = false;
    let pending = false;
    const id = workspaceId;
    async function refresh() {
      if (pending || document.visibilityState === 'hidden') return;
      pending = true;
      try {
        const result = await heartbeat(id);
        if (!disposed) {
          members = result.slice().sort((a, b) => Date.parse(b.lastSeenAt) - Date.parse(a.lastSeenAt));
          error = false;
        }
      } catch {
        if (!disposed) { error = true; members = []; }
      } finally {
        pending = false;
        if (!disposed) loading = false;
      }
    }
    void refresh();
    const interval = window.setInterval(() => void refresh(), 30000);
    const visible = () => { if (document.visibilityState === 'visible') void refresh(); };
    document.addEventListener('visibilitychange', visible);
    return () => { disposed = true; window.clearInterval(interval); document.removeEventListener('visibilitychange', visible); };
  });
</script>

<button class="presence-pill" onclick={() => dialog.showModal()} aria-haspopup="dialog"
  aria-label={t('Online members', 'Thành viên trực tuyến') + ` (${members.length})`}
  title={t('Online members', 'Thành viên trực tuyến')}>
  <span class="avatars" aria-hidden="true">
    {#each members.slice(0, 3) as member (member.userId)}
      <span class="avatar">{initials(member.displayName || member.email)}</span>
    {:else}<Users size={18} />{/each}
  </span>
  <span>{loading ? '…' : error ? '—' : members.length}</span>
</button>

<dialog bind:this={dialog} class="presence-dialog" aria-labelledby="online-members-title" onclose={() => { query = ''; }}>
  <div class="dialog-title">
    <h2 id="online-members-title">{t('Online members', 'Thành viên trực tuyến')} ({members.length})</h2>
    <button class="icon-btn" onclick={() => dialog.close()} aria-label={t('Close', 'Đóng')}><X size={20} /></button>
  </div>
  <input class="member-filter" type="search" bind:value={query} aria-label={t('Search online members by name or email', 'Tìm thành viên trực tuyến theo tên hoặc email')} placeholder={t('Search name or email', 'Tìm theo tên hoặc email')} />
  {#if error}<p role="status">{t('Could not refresh online members.', 'Không thể cập nhật thành viên trực tuyến.')}</p>
  {:else if loading}<p role="status">{t('Loading…', 'Đang tải…')}</p>
  {:else if members.length === 0}<p>{t('No members are currently online.', 'Hiện chưa có thành viên trực tuyến.')}</p>
  {:else}
    <ul>
      {#each filtered as member (member.userId)}
        <li><span class="avatar" aria-hidden="true">{initials(member.displayName || member.email)}</span>
          <div class="identity"><strong>{member.displayName || member.email}</strong><span>{member.email}</span></div>
          <span class="role">{enumLabel(member.role)}</span>
        </li>
      {:else}<li>{t('No matching members.', 'Không có thành viên phù hợp.')}</li>{/each}
    </ul>
  {/if}
  <a class="manage" href={resolve('/(app)/settings') + '?section=team'} onclick={() => dialog.close()}><Users size={17} />{t('Manage workspace members', 'Quản lý thành viên không gian')}</a>
</dialog>

<style>
  .presence-pill { display:flex; align-items:center; gap:7px; border:0; border-radius:999px; padding:4px 10px 4px 4px; background:var(--surface-hover, color-mix(in srgb, var(--ink) 9%, transparent)); color:var(--ink); cursor:pointer; flex-shrink:0; }
  .avatars { display:flex; align-items:center; padding-left:5px; }
  .avatar { display:inline-flex; align-items:center; justify-content:center; width:30px; height:30px; border-radius:50%; background:var(--accent); color:var(--on-primary); font-size:11px; font-weight:700; border:2px solid var(--surface, #252525); flex-shrink:0; }
  .avatars .avatar { margin-left:-5px; }
  .presence-dialog { width:min(520px, calc(100vw - 32px)); max-height:80vh; padding:24px; border:1px solid var(--line); border-radius:16px; background:var(--surface); color:var(--ink); }
  .member-filter { width:100%; margin-top:16px; padding:10px 12px; border:1px solid var(--line); border-radius:8px; background:var(--paper); color:var(--ink); }
  .dialog-title { display:flex; align-items:center; justify-content:space-between; gap:16px; }
  h2 { font-size:18px; margin:0; }
  ul { list-style:none; margin:16px 0; padding:0; }
  li { display:flex; align-items:center; gap:10px; padding:12px 0; border-bottom:1px solid var(--line); }
  .identity { display:grid; gap:3px; min-width:0; flex:1; overflow-wrap:anywhere; }
  .identity span, .role { font-size:12px; color:var(--muted); }
  .role { text-align:right; }
  .manage { display:flex; align-items:center; justify-content:center; gap:8px; padding:12px; margin-top:16px; border-radius:8px; background:var(--accent); color:var(--on-primary); text-decoration:none; font-weight:600; }
  @media(max-width:600px) { .avatars .avatar:nth-child(n+2) { display:none; } .avatar { width:25px; height:25px; } .presence-pill { gap:4px; padding-right:6px; } }
</style>
