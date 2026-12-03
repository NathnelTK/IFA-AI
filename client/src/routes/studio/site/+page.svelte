<script lang="ts">
  import { ApiError, apiErrorMessage, siteManagementApi } from '$lib/api';
  import SitePresenceEditor from '$lib/components/studio/SitePresenceEditor.svelte';
  import { canEditPrivatePresence, managedPresenceKind } from '$lib/publicPresence';
  import { session } from '$lib/stores/sessionStore';

  $: workspace = $session.workspaces?.find((item) => item.id === $session.activeWorkspaceId);
  $: draftOnly = canEditPrivatePresence(workspace, $session.earlyAccessWorkspaceId);
  $: kind = managedPresenceKind(workspace) ?? (draftOnly ? workspace?.type : null);
  $: editorId = workspace && kind && $session.studioFeatures.publicPresence ? workspace.id : null;
  $: presence = editorId ? siteManagementApi.presence(editorId) : null;
  $: title = kind === 'Individual' ? 'Public educator profile' : kind === 'Organization' ? 'Organization site' : 'Public presence';
</script>

<svelte:head><title>{title} | Witforge Studio</title></svelte:head>

<section class="mx-auto max-w-4xl px-4 py-8 sm:px-6">
  <p class="text-xs font-bold uppercase tracking-[0.18em] text-ifa-pine">Studio</p>
  <h1 class="mt-2 text-3xl font-bold">{title}</h1>
  {#if workspace && editorId && presence}
    <p class="mt-2 text-sm text-ifa-text-secondary">{kind === 'Organization' ? 'Build a multi-page course site for your organization.' : 'Introduce yourself to learners on one page with your selected work, expertise, and published courses.'}</p>
    {#key editorId}
      {#await presence}
        <p role="status" class="mt-6">Loading public presence...</p>
      {:then result}
        {#if (kind === 'Individual' && result.kind === 'Educator') || (kind === 'Organization' && result.kind === 'Organization')}
          <SitePresenceEditor {workspace} presence={result} {draftOnly} />
        {:else}
          <p role="alert" class="mt-6">This editor is unavailable for the selected workspace.</p>
        {/if}
      {:catch cause}
        <p role="alert" class="mt-6">{cause instanceof ApiError && cause.status === 404 ? 'Public presence is not enabled for this deployment.' : cause instanceof ApiError && cause.status === 403 ? 'You do not have permission to manage public presence for this workspace.' : apiErrorMessage(cause, 'Public presence could not be loaded.')}</p>
        <button type="button" class="mt-3 text-sm font-semibold underline" on:click={() => { if (editorId) presence = siteManagementApi.presence(editorId); }}>Retry</button>
      {/await}
    {/key}
  {:else if kind && !$session.studioFeatures.publicPresence}
    <p class="mt-4 text-sm text-ifa-text-secondary">Public presence is not enabled for this deployment.</p>
  {:else}
    <p class="mt-4 text-sm text-ifa-text-secondary">Select a verified individual or organization workspace where you are an owner or admin to manage its public presence.</p>
  {/if}
</section>
