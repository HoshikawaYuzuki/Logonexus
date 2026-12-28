<script lang="ts">
  import { t, dateLocale } from '#lib/i18n.svelte.js';
  import { workspaceSession as session } from '#lib/stores/session.svelte.js';
  import { apiFetch, apiMutate } from '#lib/api/http.js';
  import { page } from '$app/state';
  let current = $state('');
  let password = $state('');
  let confirmation = $state('');
  let linkPassword = $state('');
  let message = $state('');
  let busy = $state(false);
  async function save(event: SubmitEvent, link = false) {
    event.preventDefault();
    if (busy) return;
    if (!link && password !== confirmation) {
      message = t('Passwords do not match.', 'Mật khẩu xác nhận không khớp.');
      return;
    }
    busy = true;
    message = '';
    try {
      if (link) {
        const providers = await apiFetch<{ google: boolean }>('/auth/providers');
        if (!providers.google) {
          message = t('Google sign-in is unavailable. Your password sign-in still works. Contact the administrator to enable Google.', 'Đăng nhập Google hiện chưa khả dụng. Bạn vẫn có thể đăng nhập bằng mật khẩu. Liên hệ quản trị viên để bật Google.');
          return;
        }
        const { url } = await apiMutate<{ url: string }>('/auth/link-google', 'POST', {
          jsonBody: { password: linkPassword }
        });
        if (url !== '/api/auth/link-google/continue') throw Error();
        window.location.assign(url);
      } else {
        await apiMutate('/auth/change-password', 'POST', {
          jsonBody: { currentPassword: current || null, newPassword: password }
        });
        await session.load();
        message = t("Password saved. Other sessions have been signed out.", "Đã lưu mật khẩu và đăng xuất các phiên khác.");
      }
    } catch {
      message = t("Could not update your account. Check your password and try again.", "Không thể cập nhật. Hãy kiểm tra mật khẩu rồi thử lại.");
    } finally {
      current = '';
      password = '';
      confirmation = '';
      linkPassword = '';
      busy = false;
    }
  }
</script>

{#if session.user}
  <section>
    <h2>{t("Password & security", "Mật khẩu và bảo mật")}</h2>
    {#if message}<strong role="status">{message}</strong>{/if}
    <form onsubmit={(e) => save(e)}>
      <h3>{session.user.hasPassword ? t("Change password", "Đổi mật khẩu") : t("Add a password", "Thêm mật khẩu")}</h3>
      {#if session.user.hasPassword}<label
          >{t("Current password", "Mật khẩu hiện tại")}<input
            required
            type="password"
            maxlength="128"
            autocomplete="current-password"
            bind:value={current}
          /></label
        >{/if}
      <label
        >{t("New password · 12–128 characters", "Mật khẩu mới · 12–128 ký tự")}<input
          required
          type="password"
          minlength="12"
          maxlength="128"
          autocomplete="new-password"
          bind:value={password}
        /></label
      >
      <label>{t('Confirm new password', 'Xác nhận mật khẩu mới')}<input required type="password" minlength="12" maxlength="128" autocomplete="new-password" bind:value={confirmation} /></label>
      <button class="btn-primary" disabled={busy}>{t("Save password", "Lưu mật khẩu")}</button>
    </form>
    <h3>{t("Google sign-in", "Đăng nhập Google")}</h3>
    {#if page.url.searchParams.get('authError') === 'google-unavailable'}<p role="alert">{t('Google sign-in is unavailable. Please contact the administrator.', 'Đăng nhập Google hiện chưa khả dụng. Vui lòng liên hệ quản trị viên.')}</p>{/if}
    {#if session.user.googleLinked}<p>{t("Google sign-in is linked to this account.", "Đăng nhập Google đã được liên kết với tài khoản này.")}</p>
    {:else}
      <p>{t("Confirm your password, then choose the Google account for", "Xác nhận mật khẩu, sau đó chọn tài khoản Google cho")} {session.user.email}.</p>
      <form onsubmit={(e) => save(e, true)}>
        <label
          >{t("Current password", "Mật khẩu hiện tại")}<input
            type="password"
            required
            autocomplete="current-password"
            maxlength="128"
            bind:value={linkPassword}
          /></label
        >
        <button class="btn-secondary" disabled={busy}>{t("Link Google account", "Liên kết Google")}</button>
      </form>
    {/if}
  </section>
{/if}

<style>
  section {
    padding: 20px 0 0;
    font-size: 14px;
  }
  h2,
  h3 {
    font-weight: 650;
    font-size: 17px;
  }
  p {
    color: var(--muted);
    margin: 4px 0 12px;
  }
  form {
    display: flex;
    flex-wrap: wrap;
    gap: 14px;
    align-items: end;
    border-block: 1px solid var(--line);
    padding: 20px 0;
    margin: 12px 0 20px;
  }
  form:last-child {
    border: 0;
    padding: 0;
    margin: 0;
  }
  form h3 {
    width: 100%;
  }
  label {
    display: grid;
    gap: 6px;
    min-width: min(230px, 100%);
    max-width: 100%;
  }
  input {
    padding: 9px;
    border: 1px solid var(--line);
    border-radius: 8px;
  }
</style>
