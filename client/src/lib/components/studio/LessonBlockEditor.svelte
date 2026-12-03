<script lang="ts">
  import { GripVertical, Plus, Trash2, ArrowUp, ArrowDown } from 'lucide-svelte';
  import { session } from '$lib/stores/sessionStore';
  import { readRichParagraph, sanitizeLessonHtml } from '$lib/utils/markdown';
  import RichParagraphEditor from './RichParagraphEditor.svelte';
  import { blockSource, blockTypes, joinLessonBlocks, newBlock, parseLessonBlocks, type BlockType, type LessonBlock } from './lessonBlocks';

  export let value = '';
  export let disabled = false;
  let { blocks, prefix, links } = parseLessonBlocks(value);
  let lastWritten = value;
  let dragging = -1;

  $: if (value !== lastWritten) {
    ({ blocks, prefix, links } = parseLessonBlocks(value));
    lastWritten = value;
  }

  function commit(next = blocks) {
    if (disabled) return;
    blocks = [...next];
    value = joinLessonBlocks(prefix, blocks);
    lastWritten = value;
  }

  function add(type: BlockType = 'Paragraph') {
    commit([...blocks, newBlock(type)]);
  }

  function patch(index: number, change: Partial<LessonBlock>) {
    const block = { ...blocks[index], ...change };
    block.source = blockSource(block);
    commit(blocks.map((item, position) => position === index ? block : item));
  }

  function changeType(index: number, type: BlockType) {
    const rich = readRichParagraph(blocks[index].body);
    if (rich) {
      const text = document.createElement('div');
      text.innerHTML = sanitizeLessonHtml(rich.html);
      text.querySelectorAll('br').forEach((line) => line.replaceWith('\n'));
      text.querySelectorAll('div,p,li').forEach((line) => line.append('\n'));
      patch(index, { type, body: text.textContent?.trimEnd() ?? '' });
    } else patch(index, { type });
  }

  function move(index: number, offset: number) {
    const target = index + offset;
    if (target < 0 || target >= blocks.length) return;
    const next = [...blocks];
    [next[index], next[target]] = [next[target], next[index]];
    commit(next);
  }

  function remove(index: number) {
    if (disabled) return;
    const next = blocks.filter((_, position) => position !== index);
    // Reference definitions live between visible Markdown blocks.
    if (blocks[index].gap.trim()) {
      if (index > 0) next[index - 1] = { ...next[index - 1], gap: next[index - 1].gap + blocks[index].gap };
      else prefix += blocks[index].gap;
    }
    commit(next.length ? next : [newBlock()]);
  }

  function drop(index: number) {
    if (dragging < 0 || dragging === index) return;
    const next = [...blocks];
    const [block] = next.splice(dragging, 1);
    next.splice(index, 0, block);
    dragging = -1;
    commit(next);
  }
</script>

<div class="block-editor" aria-label="Visual lesson content builder">
  <div class="block-list">
    {#each blocks as block, index (block.id)}
      <article on:dragover|preventDefault on:drop|preventDefault={() => drop(index)}>
        <header><span class="grip" aria-hidden="true" draggable={!disabled} on:dragstart={() => dragging = index} on:dragend={() => dragging = -1}><GripVertical /></span><select value={block.type} {disabled} aria-label={`Block ${index + 1} type`} on:change={(event) => changeType(index, event.currentTarget.value as BlockType)}>{#each blockTypes as type}<option>{type}</option>{/each}</select><span>Block {index + 1}</span><button type="button" on:click={() => move(index, -1)} disabled={disabled || index === 0} aria-label="Move block up"><ArrowUp /></button><button type="button" on:click={() => move(index, 1)} disabled={disabled || index === blocks.length - 1} aria-label="Move block down"><ArrowDown /></button><button type="button" on:click={() => remove(index)} disabled={disabled} aria-label="Delete block"><Trash2 /></button></header>
        {#if block.type === 'Image' || block.type === 'Link' || block.type === 'Download'}
          <div class="media-fields"><label>{block.type === 'Image' ? 'Alt text' : 'Label'}<input value={block.label} disabled={disabled} on:input={(event) => patch(index, { label: (event.currentTarget as HTMLInputElement).value })} /></label><label>URL<input type="url" value={block.url} disabled={disabled} on:input={(event) => patch(index, { url: (event.currentTarget as HTMLInputElement).value })} placeholder="https://… or /api/assets/…/download" /></label></div>
        {:else if block.type === 'Paragraph'}
          <RichParagraphEditor value={block.body} {links} {disabled} allowRefinement={$session.roles.includes('Educator') && !$session.educatorVerificationRequired} on:change={(event) => patch(index, { body: event.detail })} />
        {:else}
          <textarea value={block.body} disabled={disabled} rows={block.type === 'Code' ? 7 : block.type === 'Heading' ? 2 : 5} on:input={(event) => patch(index, { body: (event.currentTarget as HTMLTextAreaElement).value })} aria-label={`${block.type} block content`} placeholder={block.type === 'Code' ? 'Paste code without fence markers' : `Write ${block.type.toLowerCase()} content`}></textarea>
        {/if}
      </article>
    {/each}
  </div>
  <div class="add-row"><span>Add content</span>{#each blockTypes as type}<button type="button" on:click={() => add(type)} {disabled}><Plus />{type}</button>{/each}</div>
</div>

<style>
  .block-editor,select,textarea,.media-fields input,.add-row button{color:var(--wf-text)}.grip{cursor:grab}.grip :global(svg){width:.85rem;height:.95rem}textarea:focus-visible{outline:2px solid var(--wf-focus);outline-offset:-2px}
  .block-editor{border:1px solid var(--wf-border);background:var(--wf-surface-muted)}.block-list{display:grid;gap:1px;background:var(--wf-border)}article{background:var(--wf-surface-raised)}header{display:grid;grid-template-columns:1rem auto 1fr repeat(3,1.8rem);align-items:center;gap:.45rem;padding:.45rem .6rem;border-bottom:1px solid var(--wf-border)}header>:global(svg){width:.8rem;color:var(--wf-text-muted)}header select{padding:.35rem;border:1px solid var(--wf-border);background:var(--wf-surface-canvas);font-size:.58rem;font-weight:800}header span{color:var(--wf-text-muted);font-size:.52rem}header button{display:grid;place-items:center;height:1.7rem;border:1px solid var(--wf-border)}header button :global(svg){width:.7rem}textarea{width:100%;resize:vertical;padding:.8rem;border:0;background:var(--wf-surface-canvas);font-family:inherit;font-size:.66rem;line-height:1.65;outline:none}.media-fields{display:grid;grid-template-columns:.75fr 1.25fr;gap:.6rem;padding:.7rem}.media-fields label{font-size:.55rem;font-weight:800}.media-fields input{width:100%;margin-top:.3rem;padding:.55rem;border:1px solid var(--wf-border);background:var(--wf-surface-canvas);font-size:.62rem}.add-row{display:flex;flex-wrap:wrap;align-items:center;gap:.35rem;padding:.65rem}.add-row span{margin-right:.3rem;color:var(--wf-text-muted);font-size:.55rem;font-weight:800;text-transform:uppercase}.add-row button{display:inline-flex;align-items:center;gap:.25rem;padding:.4rem .55rem;border:1px solid var(--wf-border);background:var(--wf-surface-raised);font-size:.54rem;font-weight:750}.add-row button :global(svg){width:.65rem}@media(max-width:600px){.media-fields{grid-template-columns:1fr}header{grid-template-columns:1rem auto 1fr repeat(3,1.7rem)}}
</style>
