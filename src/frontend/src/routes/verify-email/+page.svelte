<script lang="ts">
  import { onMount } from 'svelte';
  import { replaceState } from '$app/navigation';
  import { page } from '$app/state';
  import { t } from '#lib/i18n.svelte.js';
  import { apiMutate, ApiHttpError } from '#lib/api/http.js';

  let userId = $state('');
  let token = $state('');
  let ready = $state(false);
  let busy = $state(false);
  let confirmed = $state(false);
  let error = $state('');

  onMount(() => {
    const params = new URLSearchParams(window.location.hash.slice(1));
    userId = params.get('userId') ?? '';
    token = params.get('token') ?? '';
    ready = true;
  });

  async function confirmEmail() {
    if (busy || !userId || !token) return;
    busy = true;
    error = '';
    try {
      await apiMutate('/auth/verify-email', 'POST', { jsonBody: { userId, token } });
      confirmed = true;
      token = '';
      const cleanUrl = new URL(window.location.href);
      cleanUrl.hash = '';
      replaceState(cleanUrl, page.state);
    } catch (cause) {
      error = cause instanceof ApiHttpError && cause.code === 'InvalidVerificationLink'
        ? t('This verification link is invalid or has expired. Request a new email on the sign-in page.', 'Liên kết xác minh không hợp lệ hoặc đã hết hạn. Hãy yêu cầu email mới trên trang đăng nhập.')
        : t('Could not verify your email. Check your connection and try again.', 'Chưa thể xác minh email. Hãy kiểm tra kết nối và thử lại.');
    } finally { busy = false; }
  }
</script>

<svelte:head><title>{t('Verify email · Logonexus', 'Xác minh email · Logonexus')}</title><meta name="referrer" content="no-referrer" /></svelte:head>

<section class="verify-page surface" aria-labelledby="verify-email-title">
  <h1 id="verify-email-title">{confirmed ? t('Email verified', 'Đã xác minh email') : t('Verify your email', 'Xác minh email của bạn')}</h1>
  {#if confirmed}
    <p role="status">{t('Your email is verified. You can now sign in to your workspace.', 'Email đã được xác minh. Bạn có thể đăng nhập vào không gian làm việc.')}</p>
    <a class="btn-primary" href="/login" data-sveltekit-reload>{t('Sign in to your account', 'Đăng nhập tài khoản')}</a>
  {:else if ready && (!userId || !token)}
    <p role="alert">{t('This verification link is incomplete. Open the full link from your email or request another on the sign-in page.', 'Liên kết xác minh chưa đầy đủ. Hãy mở liên kết đầy đủ trong email hoặc yêu cầu email khác trên trang đăng nhập.')}</p>
    <a class="btn-secondary" href="/login?verify=1" data-sveltekit-reload>{t('Request another verification email', 'Yêu cầu email xác minh mới')}</a>
  {:else}
    <p>{t('Select the button below to confirm that you can access this email address.', 'Bấm nút bên dưới để xác nhận bạn có thể truy cập địa chỉ email này.')}</p>
    {#if error}<p role="alert">{error}</p>{/if}
    <button class="btn-primary" disabled={!ready || busy} onclick={confirmEmail}>{busy ? t('Verifying…', 'Đang xác minh…') : t('Verify email', 'Xác minh email')}</button>
    {#if error}<a class="btn-secondary" href="/login?verify=1" data-sveltekit-reload>{t('Request a new verification email', 'Yêu cầu email xác minh mới')}</a>{/if}
  {/if}
</section>

<style>
  .verify-page { max-width: 620px; margin: 32px auto; padding: 28px; display: grid; gap: 18px; }
  h1 { font-size: 25px; font-weight: 650; }
  p { line-height: 1.6; overflow-wrap: anywhere; }
  a, button { width: fit-content; max-width: 100%; }
  [role='alert'] { color: var(--danger, #b45309); }
</style>
