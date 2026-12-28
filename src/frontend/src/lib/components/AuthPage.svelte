<script lang="ts">
  import { t, getLanguage, setLanguage } from '#lib/i18n.svelte.js';
  import LocalSignIn from './LocalSignIn.svelte';
  let { mode }: { mode: 'login' | 'register' } = $props();
  async function signedIn() {
    window.location.replace('/');
  }
</script>
<svelte:head>
  <title>{mode === 'register' ? t('Create account', 'Tạo tài khoản') : t('Sign in', 'Đăng nhập')} · Logonexus</title>
  <meta name="robots" content="noindex, nofollow" />
  <meta name="referrer" content="no-referrer" />
</svelte:head>
<main class="auth-page">
  <div class="auth-wrap">
    <div class="brand"><img src="/logonexus.svg" class="logo-light" alt="Logonexus" /><img src="/logonexus-dark.svg" class="logo-dark" alt="Logonexus" /></div>
    <button class="language" type="button" onclick={() => setLanguage(getLanguage() === 'vi' ? 'en' : 'vi')}>{getLanguage() === 'vi' ? 'English' : 'Tiếng Việt'}</button>
    <section class="auth-card" aria-labelledby="auth-title">
      <h1 id="auth-title">{mode === 'register' ? t('Create your account', 'Tạo tài khoản của bạn') : t('Welcome back', 'Chào mừng trở lại')}</h1>
      <p class="intro">{mode === 'register' ? t('Keep your tasks, notes and documents together.', 'Quản lý công việc, ghi chú và tài liệu tại một nơi.') : t('Sign in to continue to your workspace.', 'Đăng nhập để tiếp tục vào không gian làm việc.')}</p>
      <LocalSignIn {mode} done={signedIn} />
    </section>
  </div>
</main>
<style>
  .auth-page { min-height: 100dvh; padding: 40px 20px; display: grid; place-items: center; background: var(--canvas); color: var(--ink); }
  .auth-wrap { width: 100%; max-width: 460px; }
  .brand { display: flex; align-items: center; justify-content: center; gap: 10px; font-size: 21px; font-weight: 750; letter-spacing: -.7px; margin-bottom: 28px; }
  .brand img { width: 166px; height: 44px; object-fit: contain; }
  .logo-dark { display: none; }
  :global([data-theme='dark']) .logo-light { display: none; }
  :global([data-theme='dark']) .logo-dark { display: block; }
  .language { display: block; margin: 0 0 12px auto; min-height: 44px; color: var(--accent); padding: 8px; font-size: 13px; }
  .auth-card { padding: 32px; background: var(--paper); border: 1px solid var(--line); border-radius: 16px; box-shadow: var(--elevation); }
  h1 { font-size: clamp(25px, 5vw, 30px); font-weight: 650; letter-spacing: -1px; line-height: 1.2; }
  .intro { margin: 12px 0 24px; color: var(--muted); font-size: 14px; line-height: 1.65; }
  @media (max-width: 480px) { .auth-page { padding: 24px 16px; } .auth-card { padding: 24px 20px; } }
</style>
