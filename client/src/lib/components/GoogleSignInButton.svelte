<script lang="ts">
  import { onMount } from 'svelte';
  import { authApi } from '$lib/api';
  export let intent: 'SignIn' | 'Educator' | 'Learner';
  export let returnTo: string | null = null;
  let enabled = false;
  let loading = true;
  let starting = false;
  let error = '';
  onMount(async () => {
    try { enabled = (await authApi.providers()).googleOrigin === window.location.origin; }
    catch { enabled = false; }
    finally { loading = false; }
  });

  async function start() {
    if (!enabled || starting) return;
    starting = true; error = '';
    try {
      const response = await fetch('/auth/google/start', { method: 'POST', credentials: 'same-origin', redirect: 'error',
        body: new URLSearchParams({ intent, returnTo: returnTo ?? '' }) });
      if (!response.ok) throw new Error();
      const url = new URL((await response.json()).authorizeUrl);
      if (url.origin !== 'https://accounts.google.com' || url.pathname !== '/o/oauth2/v2/auth') throw new Error();
      // Navigate, rather than redirecting a form POST off-site: form-action remains 'self'.
      window.location.assign(url.href);
    } catch { error = 'Google sign-in could not start. Try again or use email.'; starting = false; }
  }
</script>

<form method="POST" action="/auth/google/start" class="google-method" on:submit|preventDefault={start}>
  <input type="hidden" name="intent" value={intent} />
  <input type="hidden" name="returnTo" value={returnTo ?? ''} />
  <button type="submit" disabled={!enabled || starting} aria-describedby={!enabled ? 'google-availability' : undefined}>{starting ? 'Opening Google...' : 'Continue with Google'}</button>
  {#if !enabled}<p id="google-availability">{loading ? 'Checking Google sign-in availability...' : 'Google sign-in is unavailable on this site. Use email instead.'}</p>{/if}
  {#if error}<p role="alert">{error}</p>{/if}
</form>

<style>
  .google-method{margin-top:1rem}.google-method button{width:100%;min-height:2.8rem;border:1px solid var(--wf-border);border-radius:999px;background:var(--wf-surface-raised);font-size:.8rem;font-weight:750}.google-method button:disabled{opacity:.65}.google-method p{margin:.4rem 0;color:var(--wf-text-muted);font-size:.72rem;text-align:center}
</style>
