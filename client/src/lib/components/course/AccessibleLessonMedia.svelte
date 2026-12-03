<script lang="ts">
  import { onDestroy } from 'svelte';
  import { Search, Volume2, Square } from 'lucide-svelte';

  export let title = 'Lesson video';
  export let youTubeVideoId: string | null | undefined = null;
  export let videoUrl: string | null | undefined = null;
  export let captionUrl: string | null | undefined = null;
  export let transcriptText = '';
  export let transcriptLanguage = 'en';

  let video: HTMLVideoElement | null = null;
  let query = '';
  let speaking = false;
  $: transcriptLines = transcriptText.split(/\r?\n/).map((text, index) => {
    const match = text.match(/^\s*\[(\d{1,2}):(\d{2})]\s*(.*)$/);
    return { index, text: match ? match[3] : text, time: match ? Number(match[1]) * 60 + Number(match[2]) : null };
  }).filter((line) => line.text.trim() && line.text.toLowerCase().includes(query.trim().toLowerCase()));

  function seek(time: number | null) {
    if (time === null || !video) return;
    video.currentTime = time;
    void video.play();
    video.focus();
  }

  function speak() {
    if (!('speechSynthesis' in window) || !transcriptText.trim()) return;
    window.speechSynthesis.cancel();
    const utterance = new SpeechSynthesisUtterance(transcriptText.replace(/^\s*\[\d{1,2}:\d{2}]\s*/gm, ''));
    utterance.lang = transcriptLanguage;
    utterance.onend = () => speaking = false;
    utterance.onerror = () => speaking = false;
    speaking = true;
    window.speechSynthesis.speak(utterance);
  }

  function stopSpeaking() {
    if (typeof window !== 'undefined' && 'speechSynthesis' in window) window.speechSynthesis.cancel();
    speaking = false;
  }

  onDestroy(stopSpeaking);
</script>

{#if youTubeVideoId || videoUrl || transcriptText.trim()}
  <section class="lesson-media" aria-labelledby="lesson-media-heading">
    <h3 id="lesson-media-heading" class="sr-only">Accessible lesson media</h3>
    {#if videoUrl}
      {#key videoUrl}
      <video bind:this={video} controls preload="metadata" playsinline crossorigin={captionUrl ? 'anonymous' : undefined} aria-label={title}>
        <source src={videoUrl} />
        {#if captionUrl}<track kind="captions" src={captionUrl} srclang={transcriptLanguage} label={`${transcriptLanguage.toUpperCase()} captions`} default />{/if}
        Your browser does not support HTML video. <a href={videoUrl}>Download the video</a>.
      </video>
      {/key}
    {:else if youTubeVideoId}
      <div class="youtube"><iframe src={`https://www.youtube-nocookie.com/embed/${youTubeVideoId}?cc_load_policy=1&hl=${encodeURIComponent(transcriptLanguage)}`} {title} loading="lazy" allow="accelerometer; autoplay; clipboard-write; encrypted-media; gyroscope; picture-in-picture" allowfullscreen></iframe></div>
    {/if}

    {#if transcriptText.trim()}
      <details class="transcript" open>
        <summary>Interactive transcript</summary>
        <div class="transcript-tools"><label><Search /><span class="sr-only">Search transcript</span><input type="search" bind:value={query} placeholder="Search transcript" /></label>{#if speaking}<button type="button" on:click={stopSpeaking}><Square />Stop reading</button>{:else}<button type="button" on:click={speak}><Volume2 />Read transcript aloud</button>{/if}</div>
        <div class="transcript-lines" aria-live="polite">{#each transcriptLines as line}<button type="button" class:seekable={line.time !== null} disabled={line.time === null || !video} on:click={() => seek(line.time)}><span>{line.time !== null ? `${Math.floor(line.time / 60)}:${String(line.time % 60).padStart(2, '0')}` : ''}</span><p>{line.text}</p></button>{:else}<p class="empty">No transcript lines match “{query}”.</p>{/each}</div>
      </details>
    {/if}
  </section>
{/if}

<style>
  .lesson-media{margin-top:1.5rem;border:1px solid var(--wf-border);background:var(--wf-surface-raised)}video{display:block;width:100%;max-height:70vh;background:#080b09}.youtube{position:relative;aspect-ratio:16/9;background:#080b09}.youtube iframe{position:absolute;inset:0;width:100%;height:100%;border:0}.transcript{border-top:1px solid var(--wf-border)}summary{cursor:pointer;padding:.85rem 1rem;font-size:.72rem;font-weight:850}.transcript-tools{display:flex;flex-wrap:wrap;align-items:center;justify-content:space-between;gap:.5rem;padding:0 1rem .8rem}.transcript-tools label{display:grid;grid-template-columns:.9rem minmax(10rem,1fr);align-items:center;gap:.45rem;padding:.55rem .7rem;border:1px solid var(--wf-border);background:var(--wf-surface-canvas)}.transcript-tools label :global(svg),.transcript-tools button :global(svg){width:.8rem}.transcript-tools input{min-width:0;background:transparent;font-size:.62rem;outline:none}.transcript-tools button{display:flex;align-items:center;gap:.35rem;padding:.55rem .7rem;border:1px solid var(--wf-border);font-size:.6rem;font-weight:800}.transcript-lines{max-height:20rem;overflow:auto;border-top:1px solid var(--wf-border)}.transcript-lines button{display:grid;width:100%;grid-template-columns:3rem 1fr;gap:.6rem;padding:.7rem 1rem;border-bottom:1px solid var(--wf-border);background:transparent;text-align:left}.transcript-lines button.seekable:hover,.transcript-lines button.seekable:focus-visible{background:var(--wf-surface-muted);outline:2px solid var(--wf-brand);outline-offset:-2px}.transcript-lines button:disabled{color:inherit;opacity:1}.transcript-lines span{color:var(--wf-brand);font-size:.58rem;font-weight:850}.transcript-lines p{font-size:.64rem;line-height:1.6}.empty{padding:1rem;color:var(--wf-text-muted);font-size:.64rem}
</style>
