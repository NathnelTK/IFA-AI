<script lang="ts">
  import { onMount } from 'svelte';
  import { apiErrorMessage, studioCoursesApi } from '$lib/api';
  import { session, signOut } from '$lib/stores/sessionStore';
  import { goto } from '$app/navigation';

  type Draft = Awaited<ReturnType<typeof studioCoursesApi.privateDrafts>>[number];
  let drafts: Draft[] = [];
  let editing = '';
  let title = '';
  let description = '';
  let busy = false;
  let error = '';
  let message = '';
  let submission = { data: '', key: '' };
  onMount(async () => {
    try { drafts = await studioCoursesApi.privateDrafts(); }
    catch (cause) { error = apiErrorMessage(cause, 'Your drafts could not be loaded.'); }
  });

  function select(draft?: Draft) {
    editing = draft?.id ?? ''; title = draft?.title ?? ''; description = draft?.description ?? ''; message = ''; error = '';
  }

  async function save() {
    if (busy || !title.trim()) return;
    busy = true; message = ''; error = '';
    const body = { title: title.trim(), description: description.trim() };
    try {
      if (editing) await studioCoursesApi.updatePrivateDraft(editing, body);
      else {
        const data = JSON.stringify(body);
        if (submission.data !== data) submission = { data, key: crypto.randomUUID() };
        editing = (await studioCoursesApi.createPrivateDraft({ ...body, clientRequestId: submission.key })).id;
        submission = { data: '', key: '' };
      }
      drafts = await studioCoursesApi.privateDrafts();
      message = 'Private draft saved.';
    } catch (cause) { error = apiErrorMessage(cause, 'Your draft could not be saved.'); }
    finally { busy = false; }
  }
</script>

<main class="mx-auto max-w-3xl px-5 py-10 sm:py-16">
  <p class="wf-kicker">{$session.workspaces?.find(w => w.id === $session.earlyAccessWorkspaceId)?.name} / Early access</p>
  <h1 class="wf-display my-5 text-5xl">Private course drafts</h1>
  <p class="text-sm leading-relaxed text-ifa-text-secondary">Start with a title and description. Only you can access these drafts. Verification unlocks the full curriculum editor, publishing and organization tools.</p>
  <form class="my-7 space-y-4 border-y border-ifa-border py-6" on:submit|preventDefault={save}>
    <label class="block font-semibold">Course title<input bind:value={title} required maxlength="200" class="mt-2 block w-full border border-ifa-border bg-ifa-card p-3" /></label>
    <label class="block font-semibold">Description<textarea bind:value={description} maxlength="2000" rows="4" class="mt-2 block w-full border border-ifa-border bg-ifa-card p-3"></textarea></label>
    <button disabled={busy || !title.trim()} class="rounded-full bg-ifa-pine px-5 py-3 text-sm font-bold text-white disabled:opacity-60">{busy ? 'Saving...' : editing ? 'Save changes' : 'Create private draft'}</button>
    {#if editing}<button type="button" disabled={busy} on:click={() => select()} class="ml-3 text-sm font-bold underline">Start another draft</button>{/if}
    {#if message}<p role="status">{message}</p>{/if}{#if error}<p role="alert" class="text-red-700">{error}</p>{/if}
  </form>
  {#if drafts.length}<h2 class="text-xl font-semibold">Saved drafts</h2><ul class="my-4 space-y-2">{#each drafts as draft (draft.id)}<li><button class="text-left font-semibold underline" disabled={busy} on:click={() => select(draft)}>{draft.title}</button></li>{/each}</ul>{/if}
  <a class="text-sm font-bold underline" href="/apply/educator">Request full educator access</a>
  <button type="button" class="ml-4 text-sm underline" on:click={() => { signOut(); void goto('/login'); }}>Sign out</button>
</main>
