import { marked } from 'marked';

export const blockTypes = ['Paragraph', 'Heading', 'Quote', 'Image', 'Link', 'Download', 'Code'] as const;
export type BlockType = typeof blockTypes[number];
export type LessonBlock = { id: string; type: BlockType; body: string; label: string; url: string; source: string; gap: string };

export function newBlock(type: BlockType = 'Paragraph'): LessonBlock {
  return { id: globalThis.crypto?.randomUUID?.() ?? `${Date.now()}-${Math.random()}`, type, body: '', label: '', url: '', source: '', gap: '' };
}

export function parseLessonBlocks(source: string) {
  // Marked normalizes line endings. Map its complete tokens back to the original
  // bytes so editing one paragraph cannot rewrite another block or its references.
  const offsets = [0];
  const text = source.replace(/\r\n|[\s\S]/g, (part, index: number) => {
    offsets.push(index + part.length);
    return part[0] === '\r' ? '\n' : part;
  });
  const tokens = marked.lexer(text);
  const blocks: LessonBlock[] = [];
  let cursor = 0, end = 0, prefix = '';
  for (const token of tokens) {
    if (token.type === 'space') continue;
    const start = text.indexOf(token.raw, cursor);
    if (start < 0) return { prefix: '', links: tokens.links, blocks: [{ ...newBlock(), body: source, source }] };
    const gap = source.slice(end, offsets[start]);
    if (blocks.length) blocks[blocks.length - 1].gap = gap;
    else prefix = gap;
    cursor = start + token.raw.length;
    end = offsets[start + token.raw.replace(/\n+$/, '').length];
    const raw = source.slice(offsets[start], end);
    const block = { ...newBlock(), source: raw, body: raw };
    const inline = token.type === 'paragraph' && token.tokens?.length === 1 && /^!?\[/.test(raw) ? token.tokens[0] : null;
    if (inline?.type === 'image' || inline?.type === 'link') {
      block.type = inline.type === 'image' ? 'Image' : inline.text.startsWith('Download:') ? 'Download' : 'Link';
      block.label = block.type === 'Download' ? inline.text.replace(/^Download:\s*/, '') : inline.text;
      block.url = inline.href;
      block.body = '';
    } else if (token.type === 'code') {
      block.type = 'Code'; block.body = token.text;
    } else if (token.type === 'heading') {
      block.type = 'Heading'; block.body = token.text;
    } else if (token.type === 'blockquote') {
      block.type = 'Quote'; block.body = token.text;
    }
    blocks.push(block);
  }
  if (blocks.length) blocks[blocks.length - 1].gap = source.slice(end);
  else { prefix = source; blocks.push(newBlock()); }
  return { prefix, links: tokens.links, blocks };
}

export function blockSource(block: LessonBlock): string {
  if (block.type === 'Heading') return `${block.source.match(/^ {0,3}(#{1,6})\s/)?.[1] ?? '##'} ${block.body.trim()}`;
  if (block.type === 'Quote') return block.body.split(/\r?\n/).map((line) => `> ${line}`).join('\n');
  if (block.type === 'Code') {
    const fence = '`'.repeat(Math.max(3, ...Array.from(block.body.matchAll(/^\s*(`+)/gm), ([, ticks]) => ticks.length + 1)));
    const language = block.source.match(/^ {0,3}(?:`{3,}|~{3,})[ \t]*([\w#+.-]+)/)?.[1] ?? '';
    return `${fence}${language}\n${block.body}\n${fence}`;
  }
  if (block.type === 'Paragraph') return block.body;
  const label = (block.label || (block.type === 'Image' ? 'Lesson image' : block.type === 'Download' ? 'Resource' : block.url)).replace(/[\\[\]]/g, '\\$&');
  const url = block.url.replace(/[\r\n]/g, '').replace(/[\\()]/g, '\\$&');
  return `${block.type === 'Image' ? '!' : ''}[${block.type === 'Download' ? 'Download: ' : ''}${label}](${url})`;
}

export function joinLessonBlocks(prefix: string, blocks: LessonBlock[]) {
  const filled = blocks.filter((block) => block.source.trim() || block.gap.trim());
  const initial = prefix.trim() && filled.length && !/[\r\n]$/.test(prefix) ? `${prefix}\n\n` : prefix;
  return initial + filled.map((block, i) => {
    if (!block.source.trim()) return block.gap;
    const needsGap = i < filled.length - 1 && (!block.gap || block.source.startsWith('<div data-lesson-paragraph=') && !/^\r?\n[ \t]*\r?\n/.test(block.gap));
    return block.source + (needsGap ? '\n\n' : '') + block.gap;
  }).join('');
}
