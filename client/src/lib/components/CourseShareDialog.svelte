<script lang="ts">
  import { createEventDispatcher } from 'svelte';
  import { Share2, Copy, X, Lock, Loader2, Mail } from 'lucide-svelte';
  import { coursesApi } from '$lib/api';

  export let isOpen = false;
  export let courseId = '';
  export let courseTitle = '';
  export let privateInvite = false;

  const dispatch = createEventDispatcher();

  let shareUrl = '';
  let shareCode = '';
  let recipientEmail = '';
  let emailQueued = false;
  let expiresAt = '';
  let requestVersion = 0;
  let copied = false;
  let generating = false;
  let error = '';
  let dialog: HTMLDialogElement;

  $: if (dialog) {
    if (isOpen && !dialog.open) dialog.showModal();
    else if (!isOpen && dialog.open) dialog.close();
  }

  async function handleGenerateShareLink() {
    if (generating) return;
    if (!courseId) {
      error = 'This course cannot be shared yet.';
      return;
    }
    generating = true;
    error = '';
    const requestedCourse = courseId;
    const version = ++requestVersion;
    try {
      const result = await coursesApi.share(courseId, privateInvite ? recipientEmail.trim() : undefined);
      if (!isOpen || requestedCourse !== courseId || version !== requestVersion) return;
      emailQueued = result.emailQueued;
      expiresAt = result.expiresAt;
      shareCode = result.shareCode || '';
      if (result.shareUrl) shareUrl = `${window.location.origin}${result.shareUrl}`;
      else if (!emailQueued) throw new Error('No invitation link was returned.');
    } catch (cause) {
      if (version === requestVersion) error = cause instanceof Error ? cause.message : 'Could not create a share link.';
    } finally {
      if (version === requestVersion) generating = false;
    }
  }

  async function handleCopyLink() {
    try {
      await navigator.clipboard.writeText(shareUrl);
      copied = true;
      setTimeout(() => (copied = false), 2000);
    } catch {
      error = 'Clipboard access is unavailable. Select the link field to copy it manually.';
    }
  }

  function handleClose() {
    isOpen = false;
    requestVersion++;
    generating = false;
    copied = false;
    emailQueued = false;
    recipientEmail = '';
    expiresAt = '';
    shareUrl = '';
    shareCode = '';
    error = '';
    dispatch('close');
  }
</script>

    <dialog bind:this={dialog} on:cancel|preventDefault={handleClose} on:close={handleClose} aria-labelledby="share-course-title" class="w-[calc(100%_-_2rem)] max-w-md bg-ifa-card text-ifa-text-primary rounded-2xl border border-ifa-border shadow-2xl p-0">
      <!-- Header -->
      <div class="flex items-center justify-between px-6 py-4 border-b border-ifa-border">
        <div class="flex items-center gap-2">
          <Share2 class="w-5 h-5 text-ifa-pine" />
          <h3 id="share-course-title" class="text-lg font-bold text-ifa-text-primary">{privateInvite ? 'Invite a learner' : 'Share Course'}</h3>
        </div>
        <button
          type="button"
          aria-label="Close share dialog"
          on:click={handleClose}
          class="p-2 text-ifa-text-muted hover:text-ifa-text-primary transition"
        >
          <X class="w-5 h-5" />
        </button>
      </div>

      <!-- Content -->
      <div class="p-6 space-y-4">
        <div>
          <p class="text-sm text-ifa-text-secondary mb-1">Course</p>
          <p class="text-sm font-semibold text-ifa-text-primary">{courseTitle}</p>
        </div>

        {#if error}
          <p role="alert" class="rounded-lg border border-red-200 bg-red-50 px-3 py-2 text-xs text-red-700">{error}</p>
        {/if}

        {#if emailQueued}
          <p role="status" class="rounded-lg bg-ifa-card-muted p-4 text-sm text-ifa-text-primary">Invitation email queued for <strong>{recipientEmail.trim()}</strong>. Delivery is not confirmed.</p>
        {:else if shareUrl}
          <div class="bg-ifa-card-muted rounded-lg p-4">
            {#if privateInvite}
              <p role="status" class="mb-3 text-sm text-ifa-text-primary">No email was queued. Send this link to <strong>{recipientEmail.trim()}</strong> from your email client, or copy it to send privately.</p>
              <a class="mb-3 inline-flex items-center gap-2 text-sm font-semibold text-ifa-pine underline" href={`mailto:${encodeURIComponent(recipientEmail.trim())}?subject=${encodeURIComponent('Your private course invitation on Witforge')}&body=${encodeURIComponent(`Sign in with this verified email address to view your invitation:\n\n${shareUrl}`)}`}><Mail class="w-4 h-4" />Open email client</a>
            {/if}
            <p class="text-xs text-ifa-text-secondary mb-2">{privateInvite ? 'Private invitation link' : 'Share Link'}</p>
            <div class="flex items-center gap-2">
              <input
                type="text"
                aria-label="Share link"
                readonly
                value={shareUrl}
                class="min-w-0 flex-1 px-3 py-2 bg-ifa-card border border-ifa-border rounded-lg text-sm text-ifa-text-primary"
              />
              <button
                type="button"
                on:click={handleCopyLink}
                class="px-3 py-2 bg-ifa-pine text-white rounded-lg text-sm font-semibold flex items-center gap-2 hover:bg-emerald-800 transition"
              >
                {#if copied}
                  <span>Copied!</span>
                {:else}
                  <Copy class="w-4 h-4" />
                  <span>Copy</span>
                {/if}
              </button>
            </div>
            {#if shareCode && !privateInvite}<p class="text-xs text-ifa-text-muted mt-2 break-all">Share Code: <span class="font-mono font-semibold">{shareCode}</span></p>{/if}
          </div>
        {:else}
          <form class="space-y-3" on:submit|preventDefault={handleGenerateShareLink}>
            {#if privateInvite}
              <label class="block text-sm font-semibold text-ifa-text-primary">Recipient email
                <input type="email" required maxlength="256" autocomplete="off" bind:value={recipientEmail} disabled={generating} placeholder="learner@example.com" class="mt-1 w-full rounded-lg border border-ifa-border bg-ifa-card px-3 py-2 text-sm" />
              </label>
              <p class="text-xs text-ifa-text-secondary">This single-use invitation expires in seven days. Only the account with this verified email can view or redeem it.</p>
            {/if}
            <button type="submit" disabled={generating} class="w-full py-2.5 bg-ifa-pine text-white rounded-xl text-sm font-semibold flex items-center justify-center gap-2 hover:bg-emerald-800 transition disabled:opacity-60">
              {#if generating}
                <Loader2 class="w-4 h-4 animate-spin" /><span>Generating...</span>
              {:else}
                <Share2 class="w-4 h-4" /><span>{privateInvite ? 'Create invitation' : 'Generate Share Link'}</span>
              {/if}
            </button>
          </form>
        {/if}
        {#if expiresAt}<p class="text-xs text-ifa-text-secondary">Expires {new Date(expiresAt).toLocaleString()}.</p>{/if}

        <div class="flex items-center gap-2 text-xs text-ifa-text-muted">
          <Lock class="w-3 h-3" />
          <span>Enrollment still follows the course's access rules. {privateInvite ? 'An invitation does not grant educator or team permissions.' : 'Only course managers can issue private invitations.'}</span>
        </div>
      </div>
    </dialog>

<style>
  dialog::backdrop { background: rgb(0 0 0 / 0.5); }
</style>
