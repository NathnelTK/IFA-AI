<script lang="ts">
  import { onMount } from 'svelte';
  import { page } from '$app/stores';
  import { workspacesApi } from '$lib/api';
  import { initSession, refreshSession } from '$lib/stores/sessionStore';

  let message = 'Checking the invitation…';
  let failed = false;
  let invitation: Awaited<ReturnType<typeof workspacesApi.previewInvitation>> | null = null;
  let token = '';
  let authenticated = false;

  onMount(async () => {
    token = $page.url.searchParams.get('token') ?? '';
    if (!token) {
      failed = true;
      message = 'This invitation link is incomplete.';
      return;
    }
    try {
      invitation = await workspacesApi.previewInvitation(token);
      const session = await initSession();
      authenticated = session.authenticated;
      if (!authenticated) {
        message = `Sign in or create the invited account (${invitation.email}) to join ${invitation.workspaceName}.`;
        return;
      }
      await workspacesApi.acceptInvitation(token);
      await refreshSession();
      message = 'The workspace invitation was accepted.';
    } catch (cause) {
      failed = true;
      message = cause instanceof Error ? cause.message : 'The invitation could not be accepted.';
    }
  });
</script>

<svelte:head><title>Workspace invitation · Witforge</title></svelte:head>

<main class="min-h-screen grid place-items-center bg-ifa-bg px-6">
  <section class="w-full max-w-md rounded-2xl border border-ifa-border bg-ifa-card p-8 text-center shadow-sm">
    <h1 class="text-2xl font-bold text-ifa-text-primary">Workspace invitation</h1>
    {#if invitation}<div class="mt-5 rounded-xl border border-ifa-border bg-ifa-card-muted p-4 text-left"><p class="text-xs font-bold uppercase tracking-wide text-ifa-pine">{invitation.role} invitation</p><h2 class="mt-1 font-bold text-ifa-text-primary">{invitation.workspaceName}</h2>{#if invitation.customMessage}<p class="mt-2 whitespace-pre-line text-sm leading-6 text-ifa-text-secondary">{invitation.customMessage}</p>{/if}<p class="mt-3 text-xs text-ifa-text-muted">Invited account: {invitation.email}</p></div>{/if}
    <p role={failed ? 'alert' : 'status'} class="mt-4 text-sm text-ifa-text-secondary">{message}</p>
    {#if invitation && !authenticated && !failed}<div class="mt-6 grid gap-2 sm:grid-cols-2"><a href={`/login?redirect=${encodeURIComponent(`${$page.url.pathname}${$page.url.search}`)}`} class="rounded-xl border border-ifa-border px-5 py-3 text-sm font-bold text-ifa-text-primary">Sign in</a><a href={`/register?redirect=${encodeURIComponent(`${$page.url.pathname}${$page.url.search}`)}`} class="rounded-xl bg-ifa-pine px-5 py-3 text-sm font-bold text-white">Create account</a></div>{/if}
    {#if !failed && message.includes('accepted')}
      <a href="/studio/courses" class="mt-6 inline-flex rounded-xl bg-ifa-pine px-5 py-3 text-sm font-bold text-white">Open Studio</a>
    {/if}
  </section>
</main>
