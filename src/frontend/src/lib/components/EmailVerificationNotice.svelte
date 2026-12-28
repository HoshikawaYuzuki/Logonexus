<script lang="ts">
  import { onMount } from 'svelte';
  import { t } from '#lib/i18n.svelte.js';
  import { apiMutate, ApiHttpError } from '#lib/api/http.js';
  import { workspaceSession as session } from '#lib/stores/session.svelte.js';
  import { emailVerificationNotice, recordVerificationDelivery, type VerificationDelivery } from '#lib/stores/emailVerification.svelte.js';

  let busy = $state(false);
  let message = $state('');
  let error = $state('');
  let retryAt = $state(0);
  let now = $state(Date.now());
  const delivery = $derived(emailVerificationNotice.email === session.user?.email.toLowerCase() ? emailVerificationNotice.delivery : null);
  const remaining = $derived(Math.max(0, Math.ceil((retryAt - now) / 1000)));

  onMount(() => {
    const timer = window.setInterval(() => { now = Date.now(); }, 1000);
    return () => window.clearInterval(timer);
  });

  async function resend() {
    if (busy || remaining || !session.user) return;
    busy = true;
    message = '';
    error = '';
    try {
      const result = await apiMutate<VerificationDelivery>('/auth/resend-verification', 'POST', { jsonBody: {} });
      recordVerificationDelivery(session.user.email, result);
      retryAt = Date.now() + Math.max(60, result.retryAfterSeconds ?? 0) * 1000;
      message = result.verificationEmailStatus === 'not-required'
        ? t('Your email is already verified.', 'Email của bạn đã được xác minh.')
        : t('Verification email sent. Check your inbox and spam folder.', 'Đã gửi email xác minh. Hãy kiểm tra hộp thư đến và thư rác.');
      await session.load();
    } catch (cause) {
      if (cause instanceof ApiHttpError && cause.status === 429) {
        retryAt = Date.now() + 60_000;
        error = t('Please wait a minute before requesting another email.', 'Vui lòng đợi một phút trước khi yêu cầu email khác.');
      } else {
        error = t('Could not send the verification email. Your account is saved. Try again later or contact the administrator.', 'Chưa gửi được email xác minh. Tài khoản đã được lưu. Hãy thử lại sau hoặc liên hệ quản trị viên.');
      }
    } finally { busy = false; }
  }
</script>

{#if session.user && !session.user.emailConfirmed}
  <section class="verification-notice" aria-label={t('Email verification', 'Xác minh email')}>
    <strong>{t('Verify your email', 'Xác minh email của bạn')}</strong>
    <p>{t('Open the verification message sent to', 'Mở thư xác minh được gửi tới')} <b>{session.user.email}</b>. {t('Verify this address to receive invitations to team workspaces.', 'Xác minh địa chỉ này để nhận lời mời vào không gian nhóm.')}</p>
    {#if delivery?.verificationEmailStatus === 'unavailable'}<p role="alert">{t('Your account was saved, but the verification email could not be sent. Try sending it again or contact the administrator.', 'Tài khoản đã được lưu nhưng chưa gửi được email xác minh. Hãy thử gửi lại hoặc liên hệ quản trị viên.')}</p>{/if}
    {#if delivery?.verificationEmailStatus === 'sent' && !message}<p role="status">{t('Verification email sent. Check your inbox and spam folder.', 'Đã gửi email xác minh. Hãy kiểm tra hộp thư đến và thư rác.')}</p>{/if}
    {#if message}<p role="status">{message}</p>{/if}
    {#if error}<p role="alert">{error}</p>{/if}
    <button class="btn-secondary" disabled={busy || remaining > 0} onclick={resend}>{busy ? t('Sending…', 'Đang gửi…') : remaining ? t(`Send again in ${remaining}s`, `Gửi lại sau ${remaining} giây`) : t('Resend verification email', 'Gửi lại email xác minh')}</button>
  </section>
{/if}

<style>
  .verification-notice { border: 1px solid var(--line); border-left: 4px solid var(--accent); border-radius: 10px; padding: 14px; margin-bottom: 18px; background: var(--surface, var(--soft)); overflow-wrap: anywhere; }
  p { margin-block: 7px; font-size: 14px; }
  button { margin-top: 4px; }
  [role='alert'] { color: var(--danger, #b45309); }
</style>
