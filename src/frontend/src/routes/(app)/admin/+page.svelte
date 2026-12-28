<script lang="ts">
  import { t, dateLocale } from '#lib/i18n.svelte.js';
  import { onMount } from 'svelte';
  import { workspaceSession as session } from '#lib/stores/session.svelte.js';
  import { apiFetch, apiMutate } from '#lib/api/http.js';
  import { normalizePhoneNumber } from '#lib/utils/phoneNumber.js';
  import Users from '@lucide/svelte/icons/users';
  import KeyRound from '@lucide/svelte/icons/key-round';
  type Account = {
    id: string;
    accountId: number;
    email: string;
    displayName: string;
    isAdmin: boolean;
    isDisabled: boolean;
    isAiAccessEnabled: boolean;
  };
  type Service = {
    provider: string;
    model: string;
    mode: 'inherited' | 'disabled' | 'override' | 'unavailable';
    configured: boolean;
    enabled: boolean;
  };
  let accountEmail = $state('');
  let accountName = $state('');
  let accountPhone = $state('');
  let accountPassword = $state('');
  let accountRole = $state('User');
  let accountAi = $state(true);
  async function createAccount(event: SubmitEvent) {
    event.preventDefault(); if(pending) return;
    const phoneNumber = normalizePhoneNumber(accountPhone);
    if (!phoneNumber) { status=t('Enter a phone number with 8–15 digits, optionally starting with +.','Nhập số điện thoại có 8–15 chữ số, có thể bắt đầu bằng +.'); return; }
    pending=true;
    try {
      await apiMutate('/admin/users','POST',{jsonBody:{email:accountEmail.trim(),displayName:accountName.trim(),phoneNumber,password:accountPassword,role:accountRole,isAiAccessEnabled:accountAi}});
      accountEmail='';accountName='';accountPhone=''; await refresh(); status=t('Account created. Share the credentials securely.','Đã tạo tài khoản. Hãy chuyển thông tin đăng nhập qua kênh riêng.');
    } catch { status=t('Could not create account. Check the details or use another email.','Không thể tạo tài khoản. Kiểm tra thông tin hoặc dùng email khác.'); }
    finally { accountPassword='';pending=false; }
  }
  let users = $state<Account[]>([]);
  let service = $state<Service | null>(null);
  let pending = $state(false);
  let filter = $state('');
  let key = $state('');
  let status = $state('');
  let filtered = $derived(
    users.filter((user) =>
      (user.displayName + ' ' + user.email + ' ' + user.accountId).toLowerCase().includes(filter.trim().toLowerCase())
    )
  );
  async function refresh() {
    if (!session.user?.isAdmin) return;
    pending = true;
    status = '';
    try {
      [users, service] = await Promise.all([
        apiFetch<Account[]>('/admin/users'),
        apiFetch<Service>('/admin/ai-key')
      ]);
    } catch {
      status = t("Cannot load administration data. Refresh your session and try again.","Không tải được dữ liệu quản trị. Làm mới phiên đăng nhập rồi thử lại.");
    } finally {
      pending = false;
    }
  }
  onMount(() => {
    void refresh();
  });
  async function toggle(user: Account, field: 'isAdmin' | 'isDisabled' | 'isAiAccessEnabled') {
    const action =
      field === 'isDisabled'
        ? user.isDisabled
          ? t("Enable", "Bật")
          : t("Disable", "Tắt")
        : field === 'isAdmin'
          ? user.isAdmin
            ? t("Remove administrator privileges for", "Gỡ quyền quản trị của")
            : t("Grant administrator privileges to", "Cấp quyền quản trị cho")
          : user.isAiAccessEnabled
            ? t("Disable AI for", "Tắt AI cho")
            : t("Enable AI for", "Bật AI cho");
    if (pending || !confirm(action + ' ' + user.email + '?')) return;
    pending = true;
    try {
      await apiMutate('/admin/users/' + user.id, 'PATCH', { jsonBody: { [field]: !user[field] } });
      user[field] = !user[field];
      status = t("Updated access for ", "Đã cập nhật quyền cho ") + user.email + '.';
      if (user.id === session.user?.id) await session.load();
    } catch {
      status = t("Update failed. Refresh to check the current permissions.","Cập nhật thất bại. Làm mới để kiểm tra quyền hiện tại.");
    } finally {
      pending = false;
    }
  }
  async function update(action: 'replace' | 'restore' | 'disable') {
    const prompt = {
      replace: t("Replace the active key for everyone?", "Thay khóa đang dùng cho mọi người?"),
      restore: t("Remove the override and use the server configuration?", "Xóa khóa thay thế và dùng cấu hình máy chủ?"),
      disable: t("Disable the provider for all users and remove the override?", "Tắt nhà cung cấp cho mọi người và xóa khóa thay thế?")
    };
    if (pending || !confirm(prompt[action])) return;
    pending = true;
    try {
      service = await apiMutate<Service>('/admin/ai-key', 'PUT', {
        jsonBody: { action, apiKey: action === 'replace' ? key : undefined }
      });
      status = t("AI key settings saved. Provider connectivity has not been tested.","Đã lưu cài đặt khóa AI. Kết nối nhà cung cấp chưa được kiểm tra.");
    } catch {
      status = t("Cannot update this key. Check the format, secure connection and server permissions.","Không cập nhật được khóa. Kiểm tra định dạng, kết nối bảo mật và quyền máy chủ.");
    } finally {
      pending = false;
      key = '';
    }
  }
</script>

{#if !session.user?.isAdmin}
  <h1>{t("Administrator access required", "Cần quyền quản trị viên")}</h1>
{:else}
  <div class="heading">
    <div>
      <h1>{t("Administration", "Quản trị")}</h1>
      <p>{t("Manage access across all workspaces.", "Quản lý quyền truy cập trên mọi không gian.")}</p>
    </div>
    <button class="btn-secondary" disabled={pending} onclick={refresh}>{t("Refresh", "Làm mới")}</button>
  </div>
  {#if status}<p role="status">{status}</p>{/if}
  <section class="surface">
    <h2>{t("Create account", "Tạo tài khoản")}</h2>
    <form onsubmit={createAccount} autocomplete="off">
      <label>{t("Display name", "Tên hiển thị")}<input required maxlength="100" bind:value={accountName}/></label>
      <label>Email<input type="email" required maxlength="254" bind:value={accountEmail}/></label>
      <label>{t('Phone number', 'Số điện thoại')}<input type="tel" required maxlength="32" autocomplete="tel" bind:value={accountPhone}/></label>
      <label>{t("Password", "Mật khẩu")}<input type="password" required minlength="12" maxlength="128" autocomplete="new-password" bind:value={accountPassword}/></label>
      <label>{t("Role", "Quyền")}<select bind:value={accountRole}><option value="User">{t('User','Người dùng')}</option><option value="Admin">{t('Admin','Quản trị viên')}</option></select></label>
      <label><input type="checkbox" bind:checked={accountAi}/>{t('Allow AI','Cho phép AI')}</label>
      <button class="btn-primary" disabled={pending}>{t("Create account", "Tạo tài khoản")}</button>
    </form>
    <p>{t('Passwords must have 12–128 characters. Email ownership is verified separately through Google linking.','Mật khẩu dài 12–128 ký tự. Quyền sở hữu email được xác minh riêng qua liên kết Google.')}</p>
  </section>
  {#if service}
    <section class="surface">
      <div class="heading">
        <h2><KeyRound size={18} />{t("AI provider", "Nhà cung cấp AI")}</h2>
        <span class:active={service.configured && service.enabled}
          >{service.configured && service.enabled ? t("Configured", "Đã cấu hình") : t("Inactive", "Chưa hoạt động")}</span
        >
      </div>
      <p>
        {service.provider} · {service.model} · {{
          inherited: t("Server configuration", "Cấu hình máy chủ"),
          override: t("Administrator key", "Khóa quản trị viên"),
          disabled: t("Disabled by administrator", "Đã tắt bởi quản trị viên"),
          unavailable: t("Key storage unavailable", "Kho khóa không khả dụng")
        }[service.mode]}
      </p>
      {#if ['Gemini', 'OpenAI', 'DeepSeek'].includes(service.provider)}
        <form
          onsubmit={(e) => {
            e.preventDefault();
            void update('replace');
          }}
        >
          <input
            type="password"
            aria-label={t("New provider API key","Khóa API mới")}
            placeholder={t("New API key","Khóa API mới")}
            autocomplete="off"
            minlength="16"
            maxlength="1024"
            required
            bind:value={key}
          />
          <button class="btn-primary" disabled={pending || !key}>{t("Replace key", "Thay khóa")}</button>
          <button
            type="button"
            class="btn-secondary"
            disabled={pending || service.mode === 'disabled'}
            onclick={() => update('disable')}>{t("Disable AI", "Tắt AI")}</button
          >
          <button
            type="button"
            class="btn-secondary"
            disabled={pending || service.mode === 'inherited'}
            onclick={() => update('restore')}>{t("Use server key", "Dùng khóa máy chủ")}</button
          >
        </form>
        <p>{t("Saved keys are hidden. Disabling AI or returning to the server key removes your saved override.","Khóa đã lưu được ẩn. Tắt AI hoặc dùng lại khóa máy chủ sẽ xóa khóa thay thế.")}</p>
      {/if}
    </section>
    <section class="surface">
      <div class="heading">
        <h2><Users size={18} />{t("Accounts", "Tài khoản")} · {filtered.length}</h2>
        <input
          type="search"
          placeholder={t("Find name, email or account ID","Tìm tên, email hoặc ID tài khoản")}
          aria-label={t("Find account","Tìm tài khoản")}
          bind:value={filter}
        />
      </div>
      <table>
        <thead><tr><th>{t("Account", "Tài khoản")}</th><th>{t("Role", "Quyền")}</th><th>{t("AI access", "Quyền AI")}</th><th>{t("Status", "Trạng thái")}</th></tr></thead>
        <tbody>
          {#each filtered as user (user.id)}
            {@const me = user.id === session.user?.id}
            <tr
              ><td
                ><strong>{user.displayName}{me ? t(' (you)', ' (bạn)') : ''}</strong>
                <p>{user.email}</p><p>{t('Account ID', 'ID tài khoản')}: {user.accountId}</p></td
              >
              <td
                ><button
                  class="btn-secondary"
                  title={user.isAdmin ? t("Remove administrator role", "Gỡ quyền quản trị") : t("Grant administrator role", "Cấp quyền quản trị")}
                  disabled={pending || me}
                  onclick={() => toggle(user, 'isAdmin')}>{user.isAdmin ? t('Admin','Quản trị viên') : t('User','Người dùng')}</button
                ></td
              >
              <td
                ><button
                  class="btn-secondary"
                  disabled={pending}
                  aria-pressed={user.isAiAccessEnabled}
                  onclick={() => toggle(user, 'isAiAccessEnabled')}
                  >{user.isAiAccessEnabled ? t("Allowed", "Cho phép") : t("Blocked", "Đã chặn")}</button
                ></td
              >
              <td
                ><button
                  class="btn-secondary"
                  disabled={pending || me}
                  onclick={() => toggle(user, 'isDisabled')}
                  >{user.isDisabled ? t("Enable account", "Mở tài khoản") : t("Disable account", "Khóa tài khoản")}</button
                ></td
              ></tr
            >
          {:else}<tr><td colspan="4">{t("No accounts match your search.", "Không có tài khoản phù hợp.")}</td></tr>{/each}
        </tbody>
      </table>
      <p>{t("Choose a role or permission to change it. Removing access signs the account out.", "Chọn quyền để thay đổi. Thu hồi quyền sẽ đăng xuất tài khoản.")}</p>
    </section>
  {:else if pending}<p>{t("Loading accounts…", "Đang tải tài khoản…")}</p>{/if}
{/if}

<style>
  h1 {
    font-size: 26px;
    font-weight: 680;
    letter-spacing: -0.03em;
  }
  h2 {
    font-size: 17px;
    font-weight: 630;
  }
  section {
    padding: 22px 24px;
    margin-top: 20px;
    overflow: auto;
  }
  .heading,
  form,
  h2 {
    display: flex;
    gap: 10px;
    align-items: center;
  }
  .heading {
    justify-content: space-between;
  }
  p {
    font-size: 13px;
    color: var(--muted);
    margin-top: 5px;
  }
  [role='status'],
  span {
    background: var(--tint);
    color: var(--ink);
    padding: 8px 12px;
    border-radius: 9px;
    font-size: 13px;
  }
  span.active {
    color: var(--accent);
  }
  form {
    margin-top: 16px;
    flex-wrap: wrap;
  }
  form input {
    flex: 1;
    min-width: 200px;
  }
  input {
    border: 1px solid var(--line);
    padding: 9px 12px;
    border-radius: 9px;
    font-size: 14px;
  }
  table {
    width: 100%;
    font-size: 14px;
    text-align: left;
    margin: 16px 0;
  }
  th,
  td {
    border-bottom: 1px solid var(--line);
    padding: 12px 10px;
  }
  th {
    font-size: 12px;
    color: var(--muted);
    font-weight: 550;
  }
  td:first-child {
    width: 45%;
    overflow-wrap: anywhere;
  }
  td button {
    font-size: 13px;
    white-space: nowrap;
  }
</style>
