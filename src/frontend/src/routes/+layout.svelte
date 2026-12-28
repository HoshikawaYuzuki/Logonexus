<script lang="ts">
  import '../app.css';
  import { onMount } from 'svelte';
  import { initializeLanguage } from '#lib/i18n.svelte.js';

  let { children } = $props();
  onMount(() => {
    initializeLanguage();
    try {
      document.documentElement.dataset.theme = localStorage.getItem('logonexus.theme') === 'dark' ? 'dark' : 'light';
    } catch { /* Storage may be disabled. */ }
  });
</script>

{@render children()}
