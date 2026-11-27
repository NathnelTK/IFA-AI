<script lang="ts">
  import { GripVertical, Plus, Trash2, ArrowUp, ArrowDown } from 'lucide-svelte';

  type BlockType = 'Paragraph' | 'Heading' | 'Quote' | 'Image' | 'Link' | 'Download' | 'Code';
  type Block = { id: string; type: BlockType; body: string; label: string; url: string };

  export let value = '';
  export let disabled = false;
  let blocks: Block[] = parse(value);
  let lastWritten = value;
  let dragging = -1;

  $: if (value !== lastWritten) {
    blocks = parse(value);
    lastWritten = value;
  }

  function id() {
    return typeof crypto !== 'undefined' && 'randomUUID' in crypto ? crypto.randomUUID() : `${Date.now()}-${Math.random()}`;
  }

  function parse(markdown: string): Block[] {
    const chunks = markdown.trim() ? markdown.split(/\n{2,}/) : [];
    const parsed = chunks.map((chunk): Block => {
      const image = chunk.match(/^!\[(.*?)]\((.*?)\)$/s);
      const link = chunk.match(/^\[(.*?)\]\((.*?)\)$/s);
      if (image) return { id: id(), type: 'Image', label: image[1], url: image[2], body: '' };
      if (link) return { id: id(), type: link[1].startsWith('Download:') ? 'Download' : 'Link', label: link[1].replace(/^Download:\s*/, ''), url: link[2], body: '' };
      if (chunk.startsWith('```') && chunk.endsWith('```')) return { id: id(), type: 'Code', body: chunk.replace(/^```[^\n]*\n?/, '').replace(/```$/, ''), label: '', url: '' };
      if (chunk.startsWith('## ')) return { id: id(), type: 'Heading', body: chunk.slice(3), label: '', url: '' };
      if (chunk.startsWith('> ')) return { id: id(), type: 'Quote', body: chunk.replace(/^> ?/gm, ''), label: '', url: '' };
      return { id: id(), type: 'Paragraph', body: chunk, label: '', url: '' };
    });
    return parsed.length ? parsed : [{ id: id(), type: 'Paragraph', body: '', label: '', url: '' }];
  }

  function serialize(block: Block): string {
    if (block.type === 'Heading') return `## ${block.body.trim()}`;
    if (block.type === 'Quote') return block.body.split('\n').map((line) => `> ${line}`).join('\n');
    if (block.type === 'Image') return `![${block.label || 'Lesson image'}](${block.url})`;
    if (block.type === 'Link') return `[${block.label || block.url}](${block.url})`;
    if (block.type === 'Download') return `[Download: ${block.label || 'Resource'}](${block.url})`;
    if (block.type === 'Code') return `\`\`\`\n${block.body}\n\`\`\``;
    return block.body;
  }

  function commit(next = blocks) {
    blocks = [...next];
    value = blocks.map(serialize).filter((item) => item.trim()).join('\n\n');
    lastWritten = value;
  }

  function add(type: BlockType = 'Paragraph') {
    commit([...blocks, { id: id(), type, body: '', label: '', url: '' }]);
  }

  function patch(index: number, change: Partial<Block>) {
    commit(blocks.map((block, position) => position === index ? { ...block, ...change } : block));
  }

  function move(index: number, offset: number) {
    const target = index + offset;
    if (target < 0 || target >= blocks.length) return;
    const next = [...blocks];
    [next[index], next[target]] = [next[target], next[index]];
    commit(next);
  }

  function remove(index: number) {
    const next = blocks.filter((_, position) => position !== index);
    commit(next.length ? next : [{ id: id(), type: 'Paragraph', body: '', label: '', url: '' }]);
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
      <article draggable={!disabled} on:dragstart={() => dragging = index} on:dragover|preventDefault on:drop={() => drop(index)}>
        <header><GripVertical aria-hidden="true" /><select value={block.type} disabled={disabled} aria-label={`Block ${index + 1} type`} on:change={(event) => patch(index, { type: (event.currentTarget as HTMLSelectElement).value as BlockType })}><option>Paragraph</option><option>Heading</option><option>Quote</option><option>Image</option><option>Link</option><option>Download</option><option>Code</option></select><span>Block {index + 1}</span><button type="button" on:click={() => move(index, -1)} disabled={disabled || index === 0} aria-label="Move block up"><ArrowUp /></button><button type="button" on:click={() => move(index, 1)} disabled={disabled || index === blocks.length - 1} aria-label="Move block down"><ArrowDown /></button><button type="button" on:click={() => remove(index)} disabled={disabled} aria-label="Delete block"><Trash2 /></button></header>
        {#if block.type === 'Image' || block.type === 'Link' || block.type === 'Download'}
          <div class="media-fields"><label>{block.type === 'Image' ? 'Alt text' : 'Label'}<input value={block.label} disabled={disabled} on:input={(event) => patch(index, { label: (event.currentTarget as HTMLInputElement).value })} /></label><label>URL<input type="url" value={block.url} disabled={disabled} on:input={(event) => patch(index, { url: (event.currentTarget as HTMLInputElement).value })} placeholder="https://… or /api/assets/…/download" /></label></div>
        {:else}
          <textarea value={block.body} disabled={disabled} rows={block.type === 'Code' ? 7 : block.type === 'Heading' ? 2 : 5} on:input={(event) => patch(index, { body: (event.currentTarget as HTMLTextAreaElement).value })} aria-label={`${block.type} block content`} placeholder={block.type === 'Code' ? 'Paste code without fence markers' : `Write ${block.type.toLowerCase()} content`}></textarea>
        {/if}
      </article>
    {/each}
  </div>
  <div class="add-row"><span>Add content</span>{#each ['Paragraph','Heading','Quote','Image','Link','Download','Code'] as type}<button type="button" on:click={() => add(type as BlockType)} disabled={disabled}><Plus />{type}</button>{/each}</div>
</div>

<style>
  .block-editor{border:1px solid var(--wf-border);background:var(--wf-surface-muted)}.block-list{display:grid;gap:1px;background:var(--wf-border)}article{background:var(--wf-surface-raised)}header{display:grid;grid-template-columns:1rem auto 1fr repeat(3,1.8rem);align-items:center;gap:.45rem;padding:.45rem .6rem;border-bottom:1px solid var(--wf-border)}header>:global(svg){width:.8rem;color:var(--wf-text-muted)}header select{padding:.35rem;border:1px solid var(--wf-border);background:var(--wf-surface-canvas);font-size:.58rem;font-weight:800}header span{color:var(--wf-text-muted);font-size:.52rem}header button{display:grid;place-items:center;height:1.7rem;border:1px solid var(--wf-border)}header button :global(svg){width:.7rem}textarea{width:100%;resize:vertical;padding:.8rem;border:0;background:var(--wf-surface-canvas);font-family:inherit;font-size:.66rem;line-height:1.65;outline:none}.media-fields{display:grid;grid-template-columns:.75fr 1.25fr;gap:.6rem;padding:.7rem}.media-fields label{font-size:.55rem;font-weight:800}.media-fields input{width:100%;margin-top:.3rem;padding:.55rem;border:1px solid var(--wf-border);background:var(--wf-surface-canvas);font-size:.62rem}.add-row{display:flex;flex-wrap:wrap;align-items:center;gap:.35rem;padding:.65rem}.add-row span{margin-right:.3rem;color:var(--wf-text-muted);font-size:.55rem;font-weight:800;text-transform:uppercase}.add-row button{display:inline-flex;align-items:center;gap:.25rem;padding:.4rem .55rem;border:1px solid var(--wf-border);background:var(--wf-surface-raised);font-size:.54rem;font-weight:750}.add-row button :global(svg){width:.65rem}@media(max-width:600px){.media-fields{grid-template-columns:1fr}header{grid-template-columns:1rem auto 1fr repeat(3,1.7rem)}}
</style>
