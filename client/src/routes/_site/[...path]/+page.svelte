<script lang="ts">
  import { beginCentralSignIn } from '$lib/auth/pkce';
  import { page } from '$app/stores';
  import { isWebLink, profileAccent } from '$lib/publicPresence';
  export let data: { site: any; basePath?: string; localSignIn?: boolean };
  $: site = data.site;
  $: storedSections = Array.isArray(site?.page?.schema?.sections) ? site.page.schema.sections : [];
  $: sections = site?.page?.pageType === 'Instructors' && site.instructors?.length && !storedSections.some((section: { type: string }) => section.type === 'instructorGrid')
    ? [...storedSections, { type: 'instructorGrid' }] : storedSections;

  function href(pageType: string): string {
    const base = data.basePath ?? '';
    return pageType.toLowerCase() === 'home' ? (base || '/') : `${base}/${pageType.toLowerCase()}`;
  }
</script>

<svelte:head>
  <title>{site.page.title} · {site.name}</title>
  {#if site.seo?.description}<meta name="description" content={site.seo.description} />{/if}
</svelte:head>

<div class="min-h-screen bg-ifa-bg text-ifa-text-primary" style:--site-accent={profileAccent(site.theme?.accent)}>
  <header class="border-b border-ifa-border bg-ifa-card/95">
    <div class="mx-auto flex max-w-7xl flex-wrap items-center justify-between gap-4 px-4 py-5 sm:px-6">
      <a href={data.basePath ?? '/'} class="text-xl font-bold" style="color:var(--site-accent)">{site.name}</a>
      <nav aria-label="Site navigation" class="flex flex-wrap gap-4 text-sm font-semibold text-slate-600">
        {#each site.navigation as item}
          <a href={href(item.pageType)} aria-current={site.page.pageType === item.pageType ? 'page' : undefined} class="hover:text-slate-950 aria-[current=page]:underline">{item.title}</a>
        {/each}
        {#if data.localSignIn}<a href={`/login?redirect=${encodeURIComponent($page.url.pathname)}`} class="font-bold" style="color:var(--site-accent)">Sign in</a>
        {:else}<button type="button" on:click={() => beginCentralSignIn(location.pathname)} class="font-bold" style="color:var(--site-accent)">Sign in</button>{/if}
      </nav>
    </div>
  </header>

  <main>
    {#each sections as section}
      {#if section.type === 'hero'}
        <section class="border-b border-slate-200 bg-slate-50 px-4 py-20 text-center sm:px-6">
          <h1 class="mx-auto max-w-4xl text-4xl font-bold tracking-tight sm:text-6xl">{section.heading ?? site.page.title}</h1>
          {#if section.subheading}<p class="mx-auto mt-5 max-w-2xl text-lg text-slate-600">{section.subheading}</p>{/if}
          {#if section.ctaLabel && isWebLink(section.ctaHref, 'https://witforge.com')}<a href={section.ctaHref} class="mt-8 inline-flex rounded-xl px-5 py-3 font-bold text-white" style="background:var(--site-accent)">{section.ctaLabel}</a>{/if}
        </section>
      {:else if section.type === 'richText'}
        <section class="mx-auto max-w-3xl px-4 py-12 sm:px-6">
          {#if section.heading}<h2 class="text-3xl font-bold">{section.heading}</h2>{/if}
          <p class="mt-4 whitespace-pre-wrap leading-7 text-slate-700">{section.body ?? ''}</p>
        </section>
      {:else if section.type === 'courseGrid'}
        <section class="mx-auto max-w-7xl px-4 py-14 sm:px-6">
          <h2 class="text-3xl font-bold">{section.heading ?? 'Courses'}</h2>
          <div class="mt-7 grid gap-5 sm:grid-cols-2 lg:grid-cols-3">
            {#each site.courses ?? [] as course}
              <article class="overflow-hidden rounded-2xl border border-ifa-border bg-ifa-card shadow-sm">
                {#if course.coverImageUrl}<img src={course.coverImageUrl} alt="" class="aspect-[16/9] w-full object-cover" />{/if}
                <div class="p-5"><p class="text-xs font-bold uppercase tracking-wide" style="color:var(--site-accent)">{course.category}</p><h3 class="mt-2 text-lg font-bold">{course.title}</h3><p class="mt-2 line-clamp-3 text-sm text-ifa-text-secondary">{course.description}</p><a href={`${data.basePath ? '' : 'https://witforge.com'}/courses/${course.id}`} class="mt-5 inline-flex font-bold" style="color:var(--site-accent)">View course</a></div>
              </article>
            {:else}
              <p class="text-sm text-ifa-text-secondary">There are no published courses yet.</p>
            {/each}
          </div>
        </section>
      {:else if section.type === 'instructorGrid'}
        <section class="mx-auto max-w-5xl px-4 py-12 sm:px-6">
          <h2 class="text-3xl font-bold">{section.heading ?? 'Teaching team'}</h2>
          <ul class="mt-6 grid gap-5 sm:grid-cols-2">{#each site.instructors ?? [] as instructor}
            <li class="border-l-2 pl-4" style="border-color:var(--site-accent)"><h3 class="text-lg font-bold">{instructor.displayName}</h3>
              {#if instructor.title}<p class="text-sm font-semibold">{instructor.title}</p>{/if}
              {#if instructor.bio}<p class="mt-2 whitespace-pre-line text-sm text-ifa-text-secondary">{instructor.bio}</p>{/if}
            </li>
          {:else}<li class="text-sm text-ifa-text-secondary">No instructors are listed yet.</li>{/each}</ul>
        </section>
      {:else if section.type === 'faq'}
        <section class="mx-auto max-w-3xl px-4 py-14 sm:px-6">
          <h2 class="text-3xl font-bold">{section.heading ?? 'Frequently asked questions'}</h2>
          <div class="mt-6 space-y-3">{#each section.items ?? [] as item}<details class="rounded-xl border border-slate-200 p-4"><summary class="cursor-pointer font-bold">{item.question}</summary><p class="mt-3 text-sm leading-6 text-slate-600">{item.answer}</p></details>{/each}</div>
        </section>
      {:else if section.type === 'contact'}
        <section class="mx-auto max-w-3xl px-4 py-14 text-center sm:px-6"><h2 class="text-3xl font-bold">{section.heading ?? 'Contact'}</h2><p class="mt-4 text-slate-600">{section.body ?? ''}</p>{#if section.email}<a href={`mailto:${section.email}`} class="mt-5 inline-flex font-bold" style="color:var(--site-accent)">{section.email}</a>{/if}</section>
      {/if}
    {/each}
  </main>

  <footer class="border-t border-slate-200 px-4 py-8 text-center text-xs text-slate-500">Courses delivered securely by <a href="https://witforge.com" class="font-bold">Witforge</a></footer>
</div>
