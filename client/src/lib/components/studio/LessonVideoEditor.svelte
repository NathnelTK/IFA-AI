<script lang="ts">
  import { onDestroy } from 'svelte';
  import { api, apiErrorMessage } from '$lib/api/client';
  import AssetUploader from '$lib/components/assets/AssetUploader.svelte';

  export let courseId: string;
  export let lessonId: string;
  export let workspaceId: string | undefined;
  export let savedVideoUrl: string;
  export let videoUrl: string;
  export let youTubeVideoId: string;
  export let captionUrl: string;
  export let transcriptText: string;
  export let transcriptLanguage: string;

  type Preview = { state: 'NotRequested' | 'Queued' | 'Running' | 'Failed' | 'Ready'; message?: string; transcriptText?: string; language?: string; webVtt?: string; captionUrl?: string };
  let editingLink = false;
  let review = false;
  let preview: Preview | null = null;
  let busy = false;
  let error = '';
  let notice = '';
  let active = '';
  let sequence = 0;
  let timer: ReturnType<typeof setTimeout>;
  let polls = 0;
  $: attached = !!(videoUrl.trim() || youTubeVideoId.trim());
  $: assetId = /^\/api\/assets\/([\da-f]{8}(?:-[\da-f]{4}){3}-[\da-f]{12})\/download$/i.exec(videoUrl)?.[1];
  $: endpoint = workspaceId && assetId && savedVideoUrl === videoUrl ? `/api/educator/courses/${courseId}/lessons/${lessonId}/video/${assetId}/transcription` : '';
  $: if (endpoint !== active) { active = endpoint; resetReview(); }
  onDestroy(() => { sequence++; clearTimeout(timer); });

  function resetReview() {
    sequence++; clearTimeout(timer); polls = 0; review = false; preview = null; error = ''; notice = ''; busy = false;
  }

  async function request(generate = false) {
    if (!endpoint || busy) return;
    clearTimeout(timer);
    const mine = ++sequence;
    const path = endpoint;
    busy = true; error = ''; review = true;
    try {
      if (generate) await api.post(path);
      const next = await api.get<Preview>(path);
      if (mine !== sequence || path !== endpoint) return;
      preview = next;
      if (['Queued', 'Running'].includes(next.state) && polls++ < 120) timer = setTimeout(() => void request(), 5000);
    } catch (cause) {
      if (mine === sequence) error = apiErrorMessage(cause, 'Could not check offline transcription.');
    } finally { if (mine === sequence) busy = false; }
  }

  function accept(kind: 'transcript' | 'captions') {
    if (preview?.state !== 'Ready' || !endpoint || active !== endpoint) return;
    if (kind === 'transcript' && preview.transcriptText) {
      if (transcriptText.trim() && transcriptText !== preview.transcriptText && !confirm('Replace your current transcript with this reviewed text? Your captions will not change.')) return;
      transcriptText = preview.transcriptText;
    } else if (kind === 'captions' && preview.captionUrl) {
      if (captionUrl && captionUrl !== preview.captionUrl && !confirm('Replace your current caption track with these reviewed cues? Your transcript will not change.')) return;
      captionUrl = preview.captionUrl;
    }
    notice = `Accepted ${kind} in this draft. Save Module Changes to keep it.`;
  }

  async function importTranscript(event: Event) {
    const input = event.currentTarget as HTMLInputElement;
    const file = input.files?.[0];
    input.value = '';
    if (!file) return;
    error = ''; notice = '';
    const forVideo = videoUrl || youTubeVideoId;
    try {
      if (file.size > 400000) throw new Error('Use a UTF-8 text file of at most 100,000 characters.');
      const text = new TextDecoder('utf-8', { fatal: true }).decode(await file.arrayBuffer());
      if (!text.trim() || text.length > 100000) throw new Error('Use a nonempty transcript of at most 100,000 characters.');
      if (forVideo !== (videoUrl || youTubeVideoId) || (transcriptText.trim() && !confirm('Replace the current transcript with your selected text file?'))) return;
      transcriptText = text;
      notice = 'Transcript imported into the draft. Save Module Changes to keep it.';
    } catch (cause) { error = cause instanceof TypeError ? 'Use a UTF-8 transcript text file.' : apiErrorMessage(cause); }
  }

  function attachCaptions(asset: { assetId: string; fileName: string; contentType: string }) {
    error = ''; notice = '';
    if (!attached || asset.contentType !== 'text/vtt') { error = 'Select a WebVTT caption file for an attached video.'; return; }
    if (captionUrl && !confirm('Replace the current caption track with your uploaded WebVTT?')) return;
    captionUrl = `/api/assets/${asset.assetId}/download`;
    notice = `${asset.fileName} selected. Save Module Changes to attach it.`;
  }
</script>

{#if !attached && !editingLink}
  <button class="media-link" type="button" on:click={() => editingLink = true}>Add a media link</button>
{:else}
  <section class="media-editor" aria-label="Lesson video">
    <div class="media-header"><strong>{attached ? 'Lesson video' : 'Add a media link'}</strong>
      <button type="button" class="media-link" on:click={() => editingLink = !editingLink}>{editingLink ? 'Close link fields' : 'Edit video source'}</button>
    </div>
    {#if editingLink}
      <label>Video source (MP4 or WebM)<input type="text" bind:value={videoUrl} maxlength="2000" placeholder="https://..." /></label>
      <label>YouTube video ID<input type="text" bind:value={youTubeVideoId} maxlength="11" placeholder="11-character ID" /></label>
      <p>Linked videos are references only. They are never downloaded for transcription.</p>
    {/if}
    {#if attached}
      <p>{assetId ? 'Uploaded video' : 'Linked video'}. Captions and a transcript are optional.</p>
      <label>Transcript and caption language<input class="language" bind:value={transcriptLanguage} maxlength="16" placeholder="en" /></label>
      <label>Your transcript<textarea bind:value={transcriptText} rows="4" maxlength="100000" placeholder="Write or paste what is said in the video."></textarea></label>
      <label>Import your transcript (.txt)<input type="file" accept=".txt,text/plain" on:change={importTranscript} /></label>
      {#if videoUrl}<label>Caption track (WebVTT)<input type="text" bind:value={captionUrl} maxlength="2000" placeholder="Upload a .vtt file or enter its HTTPS URL" /></label>
      {:else}<p>YouTube provides its own playback captions. You can still supply a lesson transcript.</p>{/if}
      {#if workspaceId && videoUrl}
        <AssetUploader purpose="CourseMaterial" {workspaceId} {courseId} accept=".vtt,text/vtt" multiple={false} label="Upload my WebVTT captions" on:busy on:complete={(event) => attachCaptions(event.detail)} />
      {/if}
      {#if assetId && workspaceId}
        {#if !endpoint}<p>Save the module to enable offline transcription of this upload.</p>
        {:else}
          <div class="local-tools">
            <button type="button" class="media-link" on:click={() => { if (review) resetReview(); else void request(); }}>{review ? 'Close local transcription' : 'Local transcription options'}</button>
            {#if review}
              <p>Whisper runs on the private asset worker. Generating a preview changes neither your transcript nor your caption track.</p>
              {#if preview?.state === 'Ready'}
                <p>Review the suggested text and timings. Detected language: <strong>{preview.language}</strong>. Your language setting stays as entered above.</p>
                <label>Generated transcript preview<textarea readonly rows="4" value={preview.transcriptText}></textarea></label>
                <button type="button" class="action" on:click={() => accept('transcript')}>Accept transcript</button>
                <label>Generated WebVTT preview<textarea readonly rows="5" value={preview.webVtt}></textarea></label>
                <button type="button" class="action" on:click={() => accept('captions')}>Accept timed captions</button>
              {:else if preview?.state === 'Queued' || preview?.state === 'Running'}
                <p role="status">{preview.state === 'Queued' ? 'Queued for the asset worker.' : 'Transcribing locally.'} You can close this panel and return later.</p>
                <button type="button" class="media-link" disabled={busy} on:click={() => request()}>Check progress</button>
              {:else if preview}
                {#if preview.state === 'Failed'}<p role="alert">{preview.message || 'Local transcription failed.'}</p>{/if}
                <button type="button" class="action" disabled={busy} on:click={() => request(true)}>{preview.state === 'Failed' ? 'Retry local generation' : 'Generate with offline Whisper'}</button>
              {:else if !busy}<button type="button" class="media-link" on:click={() => request()}>Refresh local status</button>{/if}
              {#if busy}<p role="status">Checking the local job...</p>{/if}
            {/if}
          </div>
        {/if}
      {/if}
      {#if error}<p role="alert">{error}</p>{/if}
      {#if notice}<p role="status">{notice}</p>{/if}
    {/if}
  </section>
{/if}

<style>
  .media-editor,.local-tools{display:grid;gap:.65rem;padding:.85rem;border:1px solid var(--wf-border);border-radius:.7rem;font-size:.75rem;color:var(--wf-text-primary)}
  .media-header{display:flex;justify-content:space-between;align-items:center;gap:1rem}.media-link{justify-self:start;font-size:.72rem;font-weight:650;text-decoration:underline;text-underline-offset:.2em}
  label{display:grid;gap:.25rem;font-size:.72rem;font-weight:600}input,textarea{padding:.45rem .6rem;border:1px solid var(--wf-border);border-radius:.4rem;min-width:0;background:var(--wf-surface-raised);color:inherit;font-weight:400}textarea{resize:vertical}.language{max-width:8rem}
  .action{justify-self:start;border:1px solid var(--wf-border);padding:.4rem .65rem;border-radius:.45rem;font-weight:700}.local-tools{background:var(--wf-surface-muted)}p{line-height:1.5}p[role=alert]{color:var(--wf-danger,#b42318)}button:disabled{opacity:.55}
</style>
