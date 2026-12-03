<script lang="ts">
  import { goto } from '$app/navigation';
  import { apiErrorMessage, workspacesApi } from '$lib/api';
  import { refreshSession, session, setActiveWorkspace, signInDestination } from '$lib/stores/sessionStore';

  let kind: 'Individual' | 'Organization' = 'Individual';
  let displayName = '';
  let busy = false;
  let error = '';

  async function continueTo(path: '/studio/site' | '/studio/create') {
    if (busy) return;
    busy = true; error = '';
    try {
      const result = await workspacesApi.onboard(kind, displayName.trim());
      const current = await refreshSession();
      if (current.earlyAccessWorkspaceId !== result.workspaceId && !(current.roles.includes('Educator') && current.workspaces?.some(w =>
        w.id === result.workspaceId && w.role === 'Owner' && w.status === 'Verified'))) throw new Error('Refresh your session before opening the new workspace.');
      setActiveWorkspace(result.workspaceId);
      await goto(path, { replaceState: true });
    } catch (cause) {
      // A lost response after a committed setup must not create a second workspace.
      const current = await refreshSession();
      if (current.earlyAccessWorkspaceId || (!current.educatorOnboardingRequired && current.roles.includes('Educator')
        && current.workspaces?.some(w => w.role === 'Owner' && w.status === 'Verified'))) await goto(path, { replaceState: true });
      else error = apiErrorMessage(cause, 'The workspace could not be created.');
    } finally { busy = false; }
  }
</script>

<svelte:head><title>Your teaching workspace | Witforge</title></svelte:head>
<main class="mx-auto max-w-2xl px-5 py-12 sm:py-20">
  <p class="wf-kicker">Witforge Studio / First steps</p>
  {#if $session.educatorOnboardingRequired}
    <h1 class="wf-display my-5 text-5xl">Who are you teaching as?</h1>
    <p class="text-ifa-text-secondary">Start a new private workspace. This does not join an existing organization or make a profile public.</p>
    <fieldset class="my-8 grid gap-3 sm:grid-cols-2" disabled={busy}>
      <legend class="mb-2 font-bold">Workspace type</legend>
      <label class="border border-ifa-border p-4"><input type="radio" value="Individual" bind:group={kind} /> <strong>Solo educator</strong><span class="mt-2 block text-sm">Teach under your own name.</span></label>
      <label class="border border-ifa-border p-4"><input type="radio" value="Organization" bind:group={kind} /> <strong>Organization</strong><span class="mt-2 block text-sm">Build a new teaching site for your organization.</span></label>
    </fieldset>
    <label for="workspace-name" class="block font-semibold">Workspace name <span class="text-sm font-normal">(optional)</span></label>
    <input id="workspace-name" bind:value={displayName} maxlength="160" placeholder={$session.name ?? ''} class="mt-2 w-full border border-ifa-border bg-ifa-card p-3" />
    <p class="my-6 text-sm text-ifa-text-secondary">You can prepare a private profile or site now, or skip it and start a course draft. Publishing and inviting a team require verification.</p>
    <div class="flex flex-wrap gap-3">
      <button type="button" disabled={busy || !$session.studioFeatures.publicPresence} on:click={() => continueTo('/studio/site')} class="rounded-full bg-ifa-pine px-5 py-3 text-sm font-bold text-white disabled:opacity-60">{kind === 'Individual' ? 'Configure my profile' : 'Configure my organization site'}</button>
      <button type="button" disabled={busy} on:click={() => continueTo('/studio/create')} class="rounded-full border border-ifa-border px-5 py-3 text-sm font-bold">Skip profile and create a draft</button>
    </div>
    {#if !$session.studioFeatures.publicPresence}<p class="mt-3 text-sm" role="status">The profile editor is not enabled on this site. Private course drafts are available.</p>{/if}
    {#if busy}<p role="status" class="mt-3 text-sm">Creating your workspace...</p>{/if}
    {#if error}<p role="alert" class="mt-3 text-sm text-red-700">{error}</p>{/if}
  {:else}
    <h1 class="wf-display my-5 text-4xl">Your account is already set up.</h1>
    <a class="font-semibold underline" href={signInDestination($session, null)}>Continue to your workspace</a>
  {/if}
</main>
