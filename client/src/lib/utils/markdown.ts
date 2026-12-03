import createDOMPurify from 'dompurify';
import { Marked, type Links } from 'marked';

// Classes are fixed Tailwind utilities, never arbitrary CSS or downloadable fonts.
export const paragraphFonts = { 'font-sans': 'Sans serif', 'font-serif': 'Serif', 'font-mono': 'Monospace' } as const;
export type ParagraphFont = keyof typeof paragraphFonts;
const paragraphTag = /^<div data-lesson-paragraph="(default|font-sans|font-serif|font-mono)">([\s\S]*)<\/div>$/;

export function readRichParagraph(source: string) {
  const match = source.trim().match(paragraphTag);
  return match ? { font: match[1] as ParagraphFont | 'default', html: match[2] } : null;
}

const purifier = typeof window !== 'undefined' ? createDOMPurify(window) : null;
const assetPath = /^\/api\/assets\/[\da-f]{8}(?:-[\da-f]{4}){3}-[\da-f]{12}\/download$/i;

function allowedUrl(value: string, link: boolean) {
  if (assetPath.test(value) || (link && /^#[\w-]+$/.test(value))) return true;
  if (value.length > 2048 || !/^https?:\/\/[^/\\]/i.test(value) || /[\s\\\u0000-\u001f\u007f]/.test(value)) return false;
  try {
    const url = new URL(value);
    return !url.username && !url.password && (url.origin !== window.location.origin || assetPath.test(url.pathname) && !url.search && !url.hash);
  } catch { return false; }
}

purifier?.addHook('uponSanitizeAttribute', (node, attr) => {
  const tag = node.nodeName.toLowerCase();
  const { attrName: name, attrValue: value } = attr;
  if (name === 'href' || name === 'src') attr.keepAttr = (name === 'href' ? tag === 'a' : tag === 'img') && allowedUrl(value, name === 'href');
  if (name === 'class') attr.keepAttr = tag === 'div' && Object.hasOwn(paragraphFonts, value) || tag === 'code' && /^language-[\w#+.-]{1,32}$/.test(value);
  if (name === 'start') attr.keepAttr = tag === 'ol' && /^\d{1,9}$/.test(value);
  if (name === 'align') attr.keepAttr = (tag === 'td' || tag === 'th') && /^(left|center|right)$/.test(value);
});
purifier?.addHook('afterSanitizeAttributes', (node) => {
  // GFM task lists only. Authored markup cannot introduce editable form fields.
  if (node.nodeName === 'INPUT') {
    node.setAttribute('type', 'checkbox');
    node.setAttribute('disabled', '');
  }
  if (node.nodeName === 'A' && node.hasAttribute('href')) node.setAttribute('rel', 'noreferrer noopener');
  if (node.nodeName === 'IMG' && node.hasAttribute('src')) node.setAttribute('referrerpolicy', 'no-referrer');
});

export function sanitizeLessonHtml(html: string, allowLinks = true): string {
  if (!purifier?.isSupported) return '';
  return purifier.sanitize(html, {
    ALLOWED_TAGS: ['p', 'div', 'span', 'br', 'strong', 'b', 'em', 'i', 'del', 's', 'sub', 'sup', 'kbd', 'hr', 'h1', 'h2', 'h3', 'h4', 'h5', 'h6', 'ol', 'ul', 'li', 'blockquote', 'pre', 'code', 'table', 'thead', 'tbody', 'tr', 'th', 'td', 'a', 'img', 'input'],
    ALLOWED_ATTR: ['class', 'alt', 'title', 'start', 'align', 'checked', ...(allowLinks ? ['href', 'src'] : [])],
    ALLOW_DATA_ATTR: false,
    ALLOW_ARIA_ATTR: false
  });
}

export function writeRichParagraph(html: string, font: ParagraphFont | 'default'): string {
  // One Markdown HTML block even when the edited content contains blank lines.
  return `<div data-lesson-paragraph="${Object.hasOwn(paragraphFonts, font) ? font : 'default'}">${sanitizeLessonHtml(html).replace(/\n/g, '&#10;')}</div>`;
}

const markdown = new Marked({ gfm: true, breaks: true, renderer: {
  html({ text, block }) {
    if (!block) return /^<\/?(?:b|strong|i|em|del|s|sub|sup|kbd|code|br)\s*\/?>$/i.test(text) ? text : '';
    const rich = readRichParagraph(text);
    if (!rich) return sanitizeLessonHtml(text, false);
    return `<div${rich.font === 'default' ? '' : ` class="${rich.font}"`}>${rich.html}</div>\n`;
  }
} });

export function renderMarkdown(input: string | null | undefined, links?: Links): string {
  if (!input?.trim() || !purifier?.isSupported) return '';
  // The persisted representation, AI output and old Markdown are all untrusted.
  const lexer = new markdown.Lexer(markdown.defaults);
  if (links) Object.assign(lexer.tokens.links, links);
  return sanitizeLessonHtml(markdown.parser(lexer.lex(input)));
}
