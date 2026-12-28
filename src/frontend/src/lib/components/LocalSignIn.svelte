<script lang="ts">
  import { t } from '#lib/i18n.svelte.js';
  import { page } from '$app/state';
  import { onMount } from 'svelte';
  import { goto, replaceState } from '$app/navigation';
  import { getLoginUrl } from '#lib/api/authApi.js';
  import { apiFetch, apiMutate, ApiHttpError } from '#lib/api/http.js';
  import { normalizePhoneNumber } from '#lib/utils/phoneNumber.js';
  import { type VerificationDelivery } from '#lib/stores/emailVerification.svelte.js';
  let { done, mode = 'login' }: { done: () => Promise<void>; mode?: 'login' | 'register' } = $props();
  const formId = $props.id();
  const register = $derived(mode === 'register');
  let email = $state('');
  let displayName = $state('');
  let phoneNumber = $state('');
  let password = $state('');
  let error = $state('');
  let pending = $state(false);
  let needsVerification = $state(false);
  let deliveryUnavailable = $state(false);
  let resendMessage = $state('');
  let resendCooldown = $state(0);
  let googleRegistration = $state(false);
  let googleAccount = $state<{ email: string; displayName: string } | null>(null);
  async function continueWithGoogle(event: MouseEvent) {
    event.preventDefault();
    if (pending) return;
    pending = true;
    error = '';
    try {
      const providers = await apiFetch<{ google: boolean }>('/auth/providers');
      if (!providers.google) {
        error = t('Google sign-in is unavailable. Use your email and password or contact the administrator.', 'Đăng nhập Google hiện chưa khả dụng. Hãy dùng email và mật khẩu hoặc liên hệ quản trị viên.');
        return;
      }
      window.location.assign(getLoginUrl('/'));
    } catch {
      error = t('Could not connect to Google sign-in. Please try again.', 'Không thể kết nối đăng nhập Google. Vui lòng thử lại.');
    } finally { pending = false; }
  }
  onMount(() => {
    if (page.url.searchParams.get('verify') === '1') needsVerification = true;
    const cooldownTimer = window.setInterval(() => { if (resendCooldown > 0) resendCooldown--; }, 1000);
    if (page.url.searchParams.get('auth') !== 'google-phone') return () => clearInterval(cooldownTimer);
    googleRegistration = true;
    pending = true;
    void apiFetch<{ email: string; displayName: string }>('/auth/google-registration')
      .then((account) => { googleAccount = account; })
      .catch(() => { error = t('Your Google registration expired. Continue with Google again.', 'Phiên đăng ký Google đã hết hạn. Hãy tiếp tục với Google lại.'); })
      .finally(() => { pending = false; });
    return () => clearInterval(cooldownTimer);
  });
  function clearGoogleRegistration() {
    googleRegistration = false;
    googleAccount = null;
    error = '';
    phoneNumber = '';
    const url = new URL(page.url.href);
    url.searchParams.delete('auth');
    replaceState(url, page.state);
  }
  async function completeGoogleRegistration(event: SubmitEvent) {
    event.preventDefault();
    if (pending || !googleAccount) return;
    const normalized = normalizePhoneNumber(phoneNumber);
    if (!normalized) {
      error = t('Enter a phone number with 8–15 digits, optionally starting with +.', 'Nhập số điện thoại có 8–15 chữ số, có thể bắt đầu bằng +.');
      return;
    }
    pending = true;
    error = '';
    try {
      await apiMutate('/auth/google-register', 'POST', { jsonBody: { phoneNumber: normalized } });
      clearGoogleRegistration();
      await done();
    } catch {
      error = t('Could not complete registration. Try again or continue with Google again.', 'Không thể hoàn tất đăng ký. Hãy thử lại hoặc tiếp tục với Google lại.');
    } finally { pending = false; }
  }
  async function submit(event: SubmitEvent) {
    event.preventDefault();
    if (pending) return;
    const normalizedPhoneNumber = register ? normalizePhoneNumber(phoneNumber) : null;
    if (register && !normalizedPhoneNumber) {
      error = t('Enter a phone number with 8–15 digits, optionally starting with +.', 'Nhập số điện thoại có 8–15 chữ số, có thể bắt đầu bằng +.');
      return;
    }
    pending = true;
    error = '';
    try {
      const result = await apiMutate<VerificationDelivery>(register ? '/auth/register' : '/auth/local-login', 'POST', {
        jsonBody: { email: email.trim(), password, displayName: displayName.trim(), ...(register ? { phoneNumber: normalizedPhoneNumber } : {}) }
      });
      if (register) {
        needsVerification = true;
        resendCooldown = 60;
        deliveryUnavailable = result.verificationEmailStatus === 'unavailable';
      } else {
        await done();
      }
    } catch (cause) {
      if (cause instanceof ApiHttpError && cause.code === 'EmailVerificationRequired') {
        needsVerification = true;
        return;
      }
      error = register
        ? t('Could not create account. Check your details or sign in, then try again.', 'Không tạo được tài khoản. Kiểm tra thông tin hoặc đăng nhập rồi thử lại.')
        : t('Sign-in failed. Check your details or try again later.', 'Đăng nhập thất bại. Kiểm tra thông tin hoặc thử lại sau.');
    } finally {
      password = '';
      pending = false;
    }
  }
  async function resend(event: SubmitEvent) {
    event.preventDefault();
    if (pending || resendCooldown > 0) return;
    pending = true;
    resendMessage = '';
    try {
      await apiMutate('/auth/request-email-verification', 'POST', { jsonBody: { email: email.trim() } });
      resendCooldown = 60;
      resendMessage = t('If this account needs verification, an email will be sent. Check your inbox and spam folder. Wait before requesting another.', 'Nếu tài khoản cần xác minh, email sẽ được gửi. Hãy kiểm tra hộp thư đến và thư rác. Vui lòng đợi trước khi yêu cầu lại.');
    } catch {
      resendMessage = t('Could not request an email. Wait a moment and try again.', 'Chưa thể yêu cầu email. Vui lòng đợi một lát rồi thử lại.');
    } finally { pending = false; }
  }
</script>

{#if needsVerification}
  <div role="status">
    <h2>{t('Verify your email before signing in', 'Xác minh email trước khi đăng nhập')}</h2>
    <p>{t('Open the verification link sent to your email, then return to sign in. You cannot access your workspace until verification is complete.', 'Mở liên kết xác minh gửi đến email, sau đó quay lại đăng nhập. Bạn cần xác minh trước khi truy cập không gian làm việc.')}</p>
    {#if deliveryUnavailable}<p role="alert">{t('Email delivery is currently unavailable. Please retry later or contact the administrator.', 'Hiện chưa gửi được email. Hãy thử lại sau hoặc liên hệ quản trị viên.')}</p>{/if}
  </div>
  <form onsubmit={resend} aria-busy={pending}>
    <label>Email<input type="email" required maxlength="254" autocomplete="email" bind:value={email} /></label>
    <button class="btn-secondary" disabled={pending || resendCooldown > 0}>{pending ? t('Please wait…', 'Vui lòng đợi…') : t('Resend verification email', 'Gửi lại email xác minh')}</button>
    {#if resendCooldown > 0}<small>{t('Try again in', 'Thử lại sau')} {resendCooldown}s</small>{/if}
    {#if resendMessage}<p role="status">{resendMessage}</p>{/if}
  </form>
  <a class="switch" href="/login" data-sveltekit-reload>{t('Back to sign in', 'Quay lại đăng nhập')}</a>
{:else if googleRegistration}
  <form onsubmit={completeGoogleRegistration} aria-busy={pending}>
    <h2>{t('Complete your account', 'Hoàn tất tài khoản')}</h2>
    {#if googleAccount}<p>{googleAccount.displayName} · {googleAccount.email}</p>{/if}
    <label>{t('Phone number', 'Số điện thoại')}<input type="tel" required maxlength="32" autocomplete="tel" bind:value={phoneNumber} aria-describedby={`${formId}-google-phone-help`} /></label>
    <small id={`${formId}-google-phone-help`}>{t('Use 8–15 digits. A leading +, spaces, dots and hyphens are allowed.', 'Dùng 8–15 chữ số. Có thể thêm + ở đầu, khoảng trắng, dấu chấm và dấu gạch nối.')}</small>
    {#if error}<p role="alert">{error}</p>{/if}
    <button class="btn-primary" disabled={pending || !googleAccount}>{pending ? t('Please wait…', 'Vui lòng đợi…') : t('Create account', 'Tạo tài khoản')}</button>
    <button type="button" class="switch" disabled={pending} onclick={() => { clearGoogleRegistration(); void goto('/login', { replaceState: true }); }}>{t('Back to sign in', 'Quay lại đăng nhập')}</button>
  </form>
{:else}
<form onsubmit={submit} aria-busy={pending}>
  {#if page.url.searchParams.get('authError') === 'google-unavailable'}<p role="alert">{t('Google sign-in is unavailable. Use your email and password or contact the administrator.', 'Đăng nhập Google hiện chưa khả dụng. Hãy dùng email và mật khẩu hoặc liên hệ quản trị viên.')}</p>
  {:else if page.url.searchParams.has('authError')}<p role="alert">
      {t("Google sign-in failed. If you use a password, sign in and link your matching Google account in", "Đăng nhập Google thất bại. Nếu dùng mật khẩu, hãy đăng nhập và liên kết tài khoản Google tương ứng trong")}
      {t("Settings → Account.", "Cài đặt → Tài khoản.")}
    </p>{/if}
  {#if register}<label
      >{t("Display name", "Tên hiển thị")}<input required maxlength="100" autocomplete="name" bind:value={displayName} /></label
    >{/if}
  <label
    >Email<input
      type="email"
      required
      maxlength="254"
      autocomplete="username"
      bind:value={email}
    /></label
  >
  {#if register}
    <label>{t('Phone number', 'Số điện thoại')}<input type="tel" required maxlength="32" autocomplete="tel" bind:value={phoneNumber} aria-describedby={`${formId}-registration-phone-help`} /></label>
    <small id={`${formId}-registration-phone-help`}>{t('Use 8–15 digits. A leading +, spaces, dots and hyphens are allowed.', 'Dùng 8–15 chữ số. Có thể thêm + ở đầu, khoảng trắng, dấu chấm và dấu gạch nối.')}</small>
  {/if}
  <label
    >{t("Password", "Mật khẩu")}<input
      type="password"
      required
      minlength={register ? 12 : 1}
      maxlength="128"
      autocomplete={register ? 'new-password' : 'current-password'}
      bind:value={password}
    /></label
  >
  {#if register}<small>{t("Use 12–128 characters. Already use Google here? Add a password in Settings.", "Dùng 12–128 ký tự. Nếu đã dùng Google, hãy thêm mật khẩu trong Cài đặt.")}</small
    >{/if}
  {#if error}<p role="alert">{error}</p>{/if}
  <button class="btn-primary" disabled={pending}
    >{pending ? t("Please wait…", "Vui lòng đợi…") : register ? t("Create account", "Tạo tài khoản") : t("Sign in with password", "Đăng nhập bằng mật khẩu")}</button
  >
  <a href={getLoginUrl('/')} onclick={continueWithGoogle} aria-disabled={pending} data-sveltekit-reload class="btn-secondary">{t("Continue with Google", "Tiếp tục bằng Google")}</a>
  {#if !register}<a class="switch" href="/login?verify=1" data-sveltekit-reload>{t('Request a verification email', 'Yêu cầu email xác minh')}</a>{/if}
  <a class="switch" href={register ? '/login' : '/register'}>{register ? t("Already registered? Sign in", "Đã có tài khoản? Đăng nhập") : t("Create an account", "Đăng ký tài khoản")}</a>
</form>
{/if}

<style>
  form,
  label {
    display: grid;
    gap: 6px;
    text-align: left;
    font-size: 14px;
    font-weight: 550;
  }
  form {
    gap: 14px;
    margin-block: 14px;
  }
  input {
    padding: 12px;
    min-height: 46px;
    background: var(--paper);
    color: var(--ink);
    width: 100%;
    border: 1px solid var(--line);
    border-radius: 9px;
  }
  .switch {
    min-height: 44px;
    display: grid;
    place-items: center;
    color: var(--accent);
    text-align: center;
  }
  [role='alert'] {
    color: var(--ink);
    border-left: 3px solid #dc7b42;
    padding-left: 10px;
  }
  small {
    color: var(--muted);
  }
</style>
