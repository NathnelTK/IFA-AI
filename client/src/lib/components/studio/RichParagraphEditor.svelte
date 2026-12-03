<script lang="ts">
  import { createEventDispatcher, onDestroy } from 'svelte';
  import { Bold, Italic, List, ListOrdered, Pilcrow, Sparkles } from 'lucide-svelte';
  import type { Links } from 'marked';
  import { aiApi, apiErrorMessage } from '$lib/api';
  import { paragraphFonts, readRichParagraph, renderMarkdown, sanitizeLessonHtml, writeRichParagraph, type ParagraphFont } from '$lib/utils/markdown';

  export let value: string;
  export let links: Links;
  export let disabled = false;
  export let allowRefinement = false;

  const dispatch = createEventDispatcher<{ change: string }>();
  const tools = [
    { command: 'bold', name: 'Bold', icon: Bold }, { command: 'italic', name: 'Italic', icon: Italic },
    { command: 'insertUnorderedList', name: 'Bulleted list', icon: List },
    { command: 'insertOrderedList', name: 'Numbered list', icon: ListOrdered }
  ] as const;
  let editor: HTMLDivElement;
  let lastValue: string | undefined, lastHtml = '';
  let range: Range | null = null;
  let font: ParagraphFont | 'default' = 'default';
  let active: Record<string, boolean> = {};
  let refine = false, busy = false, instruction = '', suggestion = '', message = '', ticket = 0;
  let suggestedFor: string | undefined;

  $: if (editor && value !== lastValue) load(value, links);
  $: if (disabled && refine) closeRefinement();
  onDestroy(() => { ticket++; });

  function load(source: string, references: Links) {
    const rich = readRichParagraph(source);
    font = rich?.font ?? 'default';
    editor.innerHTML = rich ? sanitizeLessonHtml(rich.html) : renderMarkdown(source, references).trim();
    lastHtml = editor.innerHTML;
    lastValue = source;
    range = null;
    closeRefinement();
  }

  function remember() {
    const selection = window.getSelection();
    if (!selection?.rangeCount || !editor.contains(selection.anchorNode) || !editor.contains(selection.focusNode)) return;
    range = selection.getRangeAt(0).cloneRange();
    active = Object.fromEntries(tools.map(({ command }) => [command, document.queryCommandState(command)]));
  }

  function write(force = false) {
    if (disabled || (!force && editor.innerHTML === lastHtml)) return;
    lastHtml = editor.innerHTML;
    lastValue = editor.textContent?.trim() || editor.querySelector('img,hr,table,input') ? writeRichParagraph(lastHtml, font) : '';
    if (busy || suggestion) {
      ticket++; busy = false; suggestion = ''; message = 'The paragraph changed. Request a new suggestion for the current text.';
    }
    dispatch('change', lastValue);
    remember();
  }

  function format(command: string) {
    if (disabled) return;
    editor.focus();
    const selection = window.getSelection();
    if (!selection) return;
    if (range && editor.contains(range.commonAncestorContainer)) {
      selection.removeAllRanges(); selection.addRange(range);
    } else if (!editor.contains(selection.anchorNode) || !editor.contains(selection.focusNode)) {
      const caret = document.createRange();
      caret.selectNodeContents(editor); caret.collapse(false);
      selection.removeAllRanges(); selection.addRange(caret);
    }
    // Native commands keep selection, typing state and browser undo together.
    document.execCommand('styleWithCSS', false, 'false');
    if (command === 'formatBlock') {
      for (const list of ['insertOrderedList', 'insertUnorderedList']) if (document.queryCommandState(list)) document.execCommand(list);
    }
    document.execCommand(command, false, command === 'formatBlock' ? 'p' : undefined);
    write(); remember();
  }

  function paste(event: ClipboardEvent) {
    event.preventDefault();
    if (!disabled) document.execCommand('insertText', false, event.clipboardData?.getData('text/plain') ?? '');
  }

  function toolbarKey(event: KeyboardEvent & { currentTarget: HTMLDivElement }) {
    if (event.target instanceof HTMLSelectElement || !['ArrowRight', 'ArrowLeft'].includes(event.key)) return;
    const controls = Array.from(event.currentTarget.querySelectorAll<HTMLElement>('button:enabled, select:enabled'));
    const index = controls.indexOf(document.activeElement as HTMLElement);
    if (index >= 0) {
      event.preventDefault();
      controls[(index + (event.key === 'ArrowRight' ? 1 : -1) + controls.length) % controls.length].focus();
    }
  }

  function closeRefinement() {
    ticket++; refine = false; busy = false; suggestion = ''; suggestedFor = undefined; instruction = ''; message = '';
  }

  async function suggest() {
    if (disabled || !allowRefinement || busy) return;
    const text = editor.innerText.trim();
    if (!text) { message = 'Write a paragraph first.'; return; }
    const prompt = `Edit this educator's paragraph for clarity. Preserve its meaning, facts and language. Return only the revised text, without markup or commentary.\nEditing instruction: ${instruction.trim() || 'Make it clearer and more concise.'}\nParagraph:\n${text}`;
    if (prompt.length > 8000) { message = 'This paragraph is too long for one AI request. Shorten it or split it into blocks.'; return; }
    const request = ++ticket;
    suggestedFor = value; suggestion = ''; message = ''; busy = true;
    try {
      const response = await aiApi.tutorChat({ message: prompt });
      if (request !== ticket || disabled || suggestedFor !== value) return;
      const reply = response.replyMarkdown?.trim();
      if (!reply || reply.length > 8000) throw new Error('The AI did not return a usable paragraph. Your original text is unchanged.');
      suggestion = reply;
    } catch (cause) {
      if (request === ticket) message = apiErrorMessage(cause, 'The AI suggestion is unavailable. Your paragraph is unchanged.');
    } finally { if (request === ticket) busy = false; }
  }

  function accept() {
    if (disabled || !allowRefinement || !suggestion || suggestedFor !== value) return;
    const text = suggestion;
    closeRefinement();
    editor.innerText = text;
    write(); editor.focus();
  }
</script>

<div class="paragraph-editor">
  <div class="tools" role="toolbar" tabindex="-1" aria-label="Paragraph formatting" on:keydown={toolbarKey}>
    {#each tools as tool}
      <button type="button" {disabled} aria-label={tool.name} title={tool.name} aria-pressed={!!active[tool.command]} on:mousedown|preventDefault={remember} on:click={() => format(tool.command)}><svelte:component this={tool.icon} aria-hidden="true" /></button>
    {/each}
    <button type="button" {disabled} aria-label="Normal paragraph" title="Normal paragraph" on:mousedown|preventDefault={remember} on:click={() => format('formatBlock')}><Pilcrow aria-hidden="true" /></button>
    <label>Paragraph font<select {disabled} value={font} on:change={(event) => { font = event.currentTarget.value as typeof font; write(true); }}><option value="default">Course default</option>{#each Object.entries(paragraphFonts) as [key, name]}<option value={key}>{name}</option>{/each}</select></label>
    {#if allowRefinement && !disabled}<button type="button" class="ai-toggle" aria-expanded={refine} on:click={() => refine ? closeRefinement() : refine = true}><Sparkles aria-hidden="true" />Refine paragraph</button>{/if}
  </div>
  <div class="writing {font === 'default' ? '' : font}" bind:this={editor} contenteditable={!disabled} role="textbox" aria-label="Paragraph block content" aria-multiline="true" aria-readonly={disabled} tabindex={disabled ? -1 : 0} data-placeholder="Write your paragraph..." spellcheck="true"
    on:input={() => write()} on:mouseup={remember} on:keyup={remember} on:blur={remember} on:paste={paste} on:drop|preventDefault></div>
  {#if refine}
    <div class="refiner">
      <label>Editing instruction <span>(optional)</span><input bind:value={instruction} maxlength="400" placeholder="Make the explanation easier for a beginner" disabled={busy} /></label>
      <p>Only this paragraph's text and your instruction are sent. Review the suggestion before changing your draft.</p>
      <button type="button" disabled={busy} on:click={suggest}>{busy ? 'Requesting suggestion...' : 'Preview suggestion'}</button>
      {#if suggestion}
        <div class="proposal"><strong>Suggested replacement</strong><p>{suggestion}</p></div>
        <p>Accept replaces this block's text and inline formatting. Its paragraph font stays the same.</p>
        <div class="decisions"><button type="button" on:click={accept}>Accept suggestion</button><button type="button" on:click={closeRefinement}>Reject suggestion</button></div>
      {/if}
      {#if message}<p role="status">{message}</p>{/if}
    </div>
  {/if}
</div>

<style>
  .paragraph-editor{color:var(--wf-text);background:var(--wf-surface-canvas)}
  .tools,.decisions{display:flex;align-items:center;flex-wrap:wrap;gap:.25rem}
  .tools,.refiner{padding:.5rem .65rem;background:var(--wf-surface-muted)}
  .tools{border-bottom:1px solid var(--wf-border)}
  button,select,input{border:1px solid var(--wf-border);border-radius:.25rem;background:var(--wf-surface-raised);color:var(--wf-text);font-size:.72rem}
  button,select{min-height:2rem;padding:.3rem .5rem}button{display:inline-flex;align-items:center;justify-content:center;gap:.35rem}button :global(svg){width:.95rem;height:.95rem}
  button[aria-pressed='true']{background:var(--wf-text);color:var(--wf-surface-canvas)}button:disabled,select:disabled{opacity:.55}
  label{font-size:.69rem;font-weight:650}.tools label{display:inline-flex;align-items:center;gap:.4rem;margin-inline-start:.3rem}.ai-toggle{margin-inline-start:auto}
  .writing{min-height:6rem;padding:.75rem .85rem;font-size:.88rem;line-height:1.65;white-space:pre-wrap;overflow-wrap:anywhere}.writing:empty:before{content:attr(data-placeholder);color:var(--wf-text-muted);pointer-events:none}
  .writing :global(p + p){margin-top:.6em}.writing :global(ul),.writing :global(ol){padding-inline-start:1.5em}.writing :global(ul){list-style:disc}.writing :global(ol){list-style:decimal}.writing :global(a){text-decoration:underline}.writing :global(pre){overflow-x:auto}
  .writing:focus-visible,button:focus-visible,select:focus-visible,input:focus-visible{outline:2px solid var(--wf-focus);outline-offset:-2px}
  .refiner{display:grid;justify-items:start;gap:.5rem;border-top:1px solid var(--wf-border)}.refiner label,.proposal{width:100%}.refiner input{display:block;width:100%;margin-top:.25rem;padding:.45rem .55rem}.refiner p,.refiner span{font-size:.73rem;color:var(--wf-text-muted)}.proposal{padding:.65rem;border-inline-start:3px solid var(--wf-focus);background:var(--wf-surface-raised);font-size:.75rem}.proposal p{white-space:pre-wrap;color:var(--wf-text);overflow-wrap:anywhere}
</style>
