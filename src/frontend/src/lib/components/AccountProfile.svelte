<script lang="ts">
  import { t } from '#lib/i18n.svelte.js';
  import { workspaceSession as session } from '#lib/stores/session.svelte.js';
  import { apiMutate, ApiHttpError } from '#lib/api/http.js';
  import { normalizePhoneNumber } from '#lib/utils/phoneNumber.js';

  let editing = $state(false);
  let displayName = $state('');
  let email = $state('');
  let phoneNumber = $state('');
  let currentPassword = $state('');
  let busy = $state(false);
  let error = $state('');
  let notice = $state('');
  let emailChanged = $derived(email.trim().toLowerCase() !== session.user?.email.toLowerCase());

  function edit() {
    if (!session.user) return;
    displayName = session.user.displayName;
    email = session.user.email;
    phoneNumber = session.user.phoneNumber ?? '';
    currentPassword = '';
    error = '';
    notice = '';
    editing = true;
  }

  function cancel() {
    editing = false;
    currentPassword = '';
    error = '';
  }

  function profileError(cause: unknown): string {
    if (cause instanceof ApiHttpError) {
      switch (cause.code) {
        case 'InvalidPhoneNumber':
          return t('Use a phone number with 8–15 digits.', 'Dùng số điện thoại có 8–15 chữ số.');
        case 'PasswordRequired':
          return t('Add a password below before changing your email.', 'Hãy thêm mật khẩu bên dưới trước khi đổi email.');
        case 'IncorrectPassword':
          return t('Your current password is incorrect.', 'Mật khẩu hiện tại không đúng.');
        case 'EmailUnavailable':
        case 'ReservedEmail':
          return t('This email cannot be used. Choose another email.', 'Email này không thể sử dụng. Hãy chọn email khác.');
        case 'ProfileConflict':
          return t('Your account changed in another session. Reload and try again.', 'Tài khoản đã thay đổi ở phiên khác. Hãy tải lại và thử lại.');
        case 'InvalidProfile':
          return t('Check your name and email, then try again.', 'Hãy kiểm tra tên và email rồi thử lại.');
      }
      if (cause.status === 401) return t('Sign in again to update your profile.', 'Hãy đăng nhập lại để cập nhật hồ sơ.');
    }
    return t('Could not save your profile. Please try again.', 'Không thể lưu hồ sơ. Hãy thử lại.');
  }

  async function save(event: SubmitEvent) {
    event.preventDefault();
    if (busy || !session.user) return;
    error = '';
    const normalizedPhone = normalizePhoneNumber(phoneNumber);
    if (!normalizedPhone) {
      error = t('Use a phone number with 8–15 digits.', 'Dùng số điện thoại có 8–15 chữ số.');
      return;
    }
    if (!displayName.trim()) {
      error = t('Enter your display name.', 'Hãy nhập tên hiển thị.');
      return;
    }
    if (emailChanged && !session.user.hasPassword) {
      error = t('Add a password below before changing your email.', 'Hãy thêm mật khẩu bên dưới trước khi đổi email.');
      return;
    }
    busy = true;
    try {
      const result = await apiMutate<{ emailChanged: boolean }>('/auth/profile', 'PATCH', {
        jsonBody: {
          displayName: displayName.trim(),
          email: email.trim(),
          phoneNumber: normalizedPhone,
          ...(emailChanged ? { currentPassword } : {})
        }
      });
      if (result.emailChanged) {
        window.location.replace('/login?verify=1');
        return;
      }
      await session.load();
      editing = false;
      notice = t('Profile saved. Other sessions have been signed out.', 'Đã lưu hồ sơ. Các phiên khác đã đăng xuất.');
    } catch (cause) {
      error = profileError(cause);
    } finally {
      currentPassword = '';
      busy = false;
    }
  }
</script>

{#if session.user}
  <section class="profile-editor" aria-label={t('Edit profile', 'Chỉnh sửa hồ sơ')}>
    {#if notice}<p class="notice" role="status">{notice}</p>{/if}
    {#if editing}
      <form onsubmit={save}>
        <h3>{t('Edit profile', 'Chỉnh sửa hồ sơ')}</h3>
        {#if error}<p class="error" role="alert">{error}</p>{/if}
        <label for="profile-display-name">{t('Display name', 'Tên hiển thị')}
          <input id="profile-display-name" required maxlength="100" autocomplete="name" bind:value={displayName} disabled={busy} />
        </label>
        <label for="profile-email">Email
          <input id="profile-email" type="email" required maxlength="254" autocomplete="email" bind:value={email} disabled={busy} />
        </label>
        <label for="profile-phone">{t('Phone number', 'Số điện thoại')}
          <input id="profile-phone" type="tel" required maxlength="32" autocomplete="tel" aria-describedby="profile-phone-help" bind:value={phoneNumber} disabled={busy} />
        </label>
        <small id="profile-phone-help">{t('Use 8–15 digits. A leading +, spaces, dots and hyphens are allowed.', 'Dùng 8–15 chữ số. Có thể thêm + ở đầu, khoảng trắng, dấu chấm và dấu gạch nối.')}</small>
        {#if emailChanged}
          {#if session.user.hasPassword}
            <label for="profile-password">{t('Current password to change email', 'Mật khẩu hiện tại để đổi email')}
              <input id="profile-password" type="password" required maxlength="128" autocomplete="current-password" bind:value={currentPassword} disabled={busy} />
            </label>
          {:else}
            <p>{t('Add a password in Password & security below before changing your email. You can still update your name and phone number.', 'Hãy thêm mật khẩu trong mục Mật khẩu và bảo mật bên dưới trước khi đổi email. Bạn vẫn có thể cập nhật tên và số điện thoại.')}</p>
          {/if}
          <p>{t('Changing your email signs you out. Verify the link sent to your new email before signing in again.', 'Đổi email sẽ đăng xuất tài khoản. Hãy xác minh liên kết gửi tới email mới trước khi đăng nhập lại.')}</p>
          {#if session.user.googleLinked}<p>{t('Your existing Google sign-in will remain linked to this account.', 'Đăng nhập Google hiện tại vẫn được liên kết với tài khoản này.')}</p>{/if}
        {/if}
        <div class="actions">
          <button class="btn-primary" disabled={busy || (emailChanged && !session.user.hasPassword)}>{busy ? t('Saving…', 'Đang lưu…') : t('Save profile', 'Lưu hồ sơ')}</button>
          <button class="btn-secondary" type="button" disabled={busy} onclick={cancel}>{t('Cancel', 'Hủy')}</button>
        </div>
      </form>
    {:else}
      <p class="verification-status">{t('Email status', 'Trạng thái email')} · {session.user.emailConfirmed ? t('Verified', 'Đã xác minh') : t('Not verified', 'Chưa xác minh')}</p>
      <button class="btn-secondary" type="button" onclick={edit}>{t('Edit profile', 'Chỉnh sửa hồ sơ')}</button>
    {/if}
  </section>
{/if}

<style>
  .profile-editor { margin-top: 18px; font-size: 14px; }
  form { display: grid; gap: 12px; max-width: 520px; }
  h3 { font-size: 16px; font-weight: 650; margin: 0; }
  label { display: grid; gap: 6px; min-width: 0; }
  input { width: 100%; min-width: 0; padding: 9px; border: 1px solid var(--line); border-radius: 8px; }
  small, p { color: var(--muted); margin: 0; }
  .error { color: var(--danger, #b91c1c); }
  .notice { margin-bottom: 12px; }
  .verification-status { margin-bottom: 10px; }
  .actions { display: flex; flex-wrap: wrap; gap: 10px; }
</style>
