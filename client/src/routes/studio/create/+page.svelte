<script lang="ts">
  import { ArrowLeft, ArrowRight, BookOpen, Files, Sparkles } from 'lucide-svelte';
  import { session } from '$lib/stores/sessionStore';
  import PrivateCourseDrafts from '$lib/components/studio/PrivateCourseDrafts.svelte';
  const methods = [
    { href: '/studio/create/manual', index: '01', title: 'Manual creation', copy: 'Define the course, build modules, and author visual lesson blocks yourself.', icon: BookOpen, tone: 'lime' },
    { href: '/studio/create/materials', index: '02', title: 'From materials', copy: 'Group raw videos, images, files, papers, and links by module, then validate and generate.', icon: Files, tone: 'coral' },
    { href: '/studio/create/ai', index: '03', title: 'AI-assisted', copy: 'Use a guided discovery conversation to produce an editable, research-aware blueprint.', icon: Sparkles, tone: 'cobalt' }
  ];
</script>

<svelte:head><title>Create a course · Witforge Studio</title></svelte:head>

{#if $session.earlyAccessWorkspaceId && !$session.roles.includes('Educator')}
  <PrivateCourseDrafts />
{:else}
<main class="method-shell">
  <a href="/studio/courses"><ArrowLeft />Back to courses</a>
  <header><p>New course</p><h1>Choose one focused way to begin.</h1><span>Start with a blank course, your materials, or an AI brief. Build lessons, review the curriculum, and publish from the same workspace.</span></header>
  <section class="method-grid" aria-label="Course creation methods">
    {#each methods as method}
      <a href={method.href} class={method.tone}><span>{method.index}</span><svelte:component this={method.icon} /><div><h2>{method.title}</h2><p>{method.copy}</p></div><ArrowRight class="arrow" /></a>
    {/each}
  </section>
</main>
{/if}

<style>
  .method-shell{width:min(100%,108rem);margin:0 auto;padding:clamp(1rem,3vw,3rem)}.method-shell>a{display:inline-flex;align-items:center;gap:.4rem;font-size:.65rem;font-weight:800}.method-shell>a :global(svg){width:.85rem}header{padding:clamp(3rem,8vh,7rem) 0}header p{color:#176b4a;font-size:.58rem;font-weight:900;letter-spacing:.16em;text-transform:uppercase}header h1{max-width:74rem;margin:1rem 0;font-family:'Newsreader Variable';font-size:clamp(3.8rem,8vw,9rem);font-weight:430;line-height:.82;letter-spacing:-.06em}header span{display:block;max-width:52rem;color:var(--wf-text-muted);font-size:.78rem;line-height:1.7}.method-grid{display:grid;grid-template-columns:repeat(3,1fr);gap:1px;border:1px solid var(--wf-border);background:var(--wf-border)}.method-grid>a{position:relative;display:grid;grid-template-rows:auto 4rem 1fr auto;min-height:28rem;padding:1.5rem;color:#17221c;text-decoration:none;overflow:hidden;transition:transform .25s cubic-bezier(.22,1,.36,1)}.method-grid>a:hover{z-index:1;transform:translateY(-6px)}.method-grid>a>span{font-size:.58rem;font-weight:900;letter-spacing:.14em}.method-grid>a>:global(svg){width:2rem}.method-grid h2{font-family:'Newsreader Variable';font-size:clamp(2.2rem,4vw,4rem);font-weight:480;line-height:.9}.method-grid p{max-width:24rem;margin-top:1rem;font-size:.68rem;line-height:1.65}.method-grid .arrow{justify-self:end;align-self:end;width:1.3rem}.lime{background:#c7f464}.coral{background:#ff735d}.cobalt{color:#f4f0e8!important;background:#3d63dd}@media(max-width:900px){header{padding:4rem 0}.method-grid{grid-template-columns:1fr}.method-grid>a{min-height:20rem}}@media(max-width:560px){.method-shell{padding:1rem}header h1{font-size:4.2rem}.method-grid>a{min-height:18rem}}
</style>
