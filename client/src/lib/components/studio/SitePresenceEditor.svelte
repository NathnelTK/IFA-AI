<script lang="ts">
  import { apiErrorMessage, siteManagementApi } from '$lib/api';
  import { isWebLink, profileAccent, workLinks, type OrganizationPageDraft, type WorkspacePresence } from '$lib/publicPresence';

  // The route keys this editor and its initial data to one authorized workspace.
  export let workspace: { id: string; name: string; slug: string };
  export let presence: WorkspacePresence;
  const workspaceId = workspace.id;
  const isOrganization = presence.kind === 'Organization';
  const profile = presence.kind === 'Educator' ? presence.profile : null;
  const site = presence.kind === 'Organization' ? presence.site : null;
  const pages = presence.kind === 'Organization' ? [...presence.pages] : [];
  const theme = JSON.parse((profile ?? site)?.themeJson || '{}');
  const home = pages.find((page) => page.pageType === 'Home');
  const homeSchema = home ? JSON.parse(home.schemaJson) : null;
  const homeHero = homeSchema?.sections.find((section: { type: string }) => section.type === 'hero');
  let savedName = profile?.displayName ?? site?.name ?? workspace.name;
  let savedSlug = profile?.slug ?? site?.slug ?? '';
  let published = (profile ?? site)?.isPublished ?? false;
  let slug = savedSlug || workspace.slug;
  let name = savedName;
  let headline = profile?.headline ?? homeHero?.subheading ?? '';
  let bio = profile?.bio ?? '';
  let expertise = (JSON.parse(profile?.expertiseJson ?? '[]') as unknown[]).filter((item) => typeof item === 'string').join(', ');
  let links = workLinks(JSON.parse(profile?.linksJson ?? '[]'));
  let accent = profileAccent(theme.accent);
  let profileLayout = ['Editorial', 'Minimal', 'Bold'].includes(theme.layout) ? theme.layout : 'Editorial';
  let heroAlignment = theme.heroAlignment === 'Center' ? 'Center' : 'Left';
  let showExpertise = theme.showExpertise !== false;
  let showCourses = theme.showCourses !== false;
  let domain = '';
  let message = '';
  let error = '';
  let working = false;

  async function saveOrganization() {
    const saved = await siteManagementApi.saveOrganizationSite(workspaceId, {
      slug, name, logoAssetId: site?.logoAssetId ?? null,
      themeJson: JSON.stringify({ ...theme, accent }), seoJson: site?.seoJson ?? '{}'
    });
    const templates = [
      { pageType: 'Home', title: 'Home', sections: [{ type: 'hero', heading: name, subheading: headline }, { type: 'courseGrid', heading: 'Courses' }] },
      { pageType: 'Courses', title: 'Courses', sections: [{ type: 'hero', heading: 'Courses' }, { type: 'courseGrid' }] },
      { pageType: 'About', title: 'About', sections: [{ type: 'hero', heading: `About ${name}`, subheading: headline }, { type: 'richText', body: 'Add your organization story, credentials, and teaching approach.' }] },
      { pageType: 'Events', title: 'Events', sections: [{ type: 'hero', heading: 'Events and live sessions' }, { type: 'richText', body: 'Upcoming public learning events will appear here.' }] },
      { pageType: 'Faq', title: 'FAQs', sections: [{ type: 'hero', heading: 'Frequently asked questions' }, { type: 'faq', items: [] }] },
      { pageType: 'Contact', title: 'Contact', sections: [{ type: 'hero', heading: 'Contact us' }, { type: 'richText', body: 'Add your official contact information.' }] },
      { pageType: 'Privacy', title: 'Privacy', sections: [{ type: 'hero', heading: 'Privacy' }, { type: 'richText', body: 'Add your organization privacy notice.' }] },
      { pageType: 'Terms', title: 'Terms', sections: [{ type: 'hero', heading: 'Terms' }, { type: 'richText', body: 'Add your organization terms of use.' }] }
    ];
    // New sites get starter pages. Saving existing sites must not reset their page bodies, visibility or navigation.
    for (const [navigationOrder, template] of templates.entries()) {
      const existing = pages.find((page) => page.pageType === template.pageType);
      let page: OrganizationPageDraft;
      if (existing) {
        if (template.pageType !== 'Home') continue;
        const schema = JSON.parse(existing.schemaJson);
        const hero = schema.sections.find((section: { type: string }) => section.type === 'hero');
        if (headline === (hero?.subheading ?? '') && !(savedName !== name && hero?.heading === savedName)) continue;
        if (hero) { hero.subheading = headline; if (hero.heading === savedName) hero.heading = name; }
        else schema.sections.unshift({ type: 'hero', heading: name, subheading: headline });
        page = { ...existing, schemaJson: JSON.stringify(schema) };
      } else {
        if (site && navigationOrder > 1) continue;
        page = { pageType: template.pageType, title: template.title, navigationOrder, isVisible: true, schemaJson: JSON.stringify({ sections: template.sections }) };
      }
      await siteManagementApi.saveOrganizationPage(workspaceId, page);
      if (existing) Object.assign(existing, page); else pages.push(page);
    }
    return saved;
  }

  async function save(event: SubmitEvent) {
    if (working) return;
    const publish = (event.submitter as HTMLButtonElement | null)?.value === 'publish';
    working = true;
    message = '';
    error = '';
    try {
      if (!isOrganization && (publish || published) && !bio.trim()) throw new Error('Add an about section before publishing your profile.');
      if (!isOrganization && links.some((link) => !isWebLink(link.url))) throw new Error('Use an HTTP or HTTPS URL without embedded credentials for each work link.');
      const saved = isOrganization ? await saveOrganization() : await siteManagementApi.saveEducatorProfile(workspaceId, {
        slug, displayName: name, headline, bio, photoAssetId: profile?.photoAssetId ?? null,
        expertiseJson: JSON.stringify(expertise.split(',').map((item) => item.trim()).filter(Boolean)),
        linksJson: JSON.stringify(links.map(({ label, url }) => ({ label: label.trim(), url: url.trim() }))),
        themeJson: JSON.stringify({ ...theme, accent, layout: profileLayout, heroAlignment, showExpertise, showCourses })
      });
      slug = savedSlug = saved.slug;
      savedName = name;
      published = saved.isPublished;
      if (publish && !published) {
        if (isOrganization) await siteManagementApi.publishOrganizationSite(workspaceId);
        else await siteManagementApi.publishEducatorProfile(workspaceId);
        published = true;
      }
      message = publish ? 'Your page is published.' : published ? 'Public changes saved.' : 'Draft saved. Your page is not public yet.';
    } catch (cause) { error = apiErrorMessage(cause, 'Your changes could not be saved.'); }
    finally { working = false; }
  }

  async function unpublish() {
    if (isOrganization || working || !published) return;
    working = true;
    error = message = '';
    try {
      await siteManagementApi.unpublishEducatorProfile(workspaceId);
      published = false;
      message = 'Profile unpublished. Your saved content is still here.';
    } catch (cause) { error = apiErrorMessage(cause, 'Your profile could not be unpublished.'); }
    finally { working = false; }
  }

  async function addDomain() {
    if (!isOrganization || working || !domain.trim()) return;
    working = true;
    error = message = '';
    try {
      const result = await siteManagementApi.addDomain(workspaceId, domain.trim());
      message = `Add TXT ${result.dns.txtName} = ${result.dns.txtValue} and CNAME ${result.dns.cnameName} = ${result.dns.cnameValue}`;
    } catch (cause) { error = apiErrorMessage(cause, 'Domain registration failed.'); }
    finally { working = false; }
  }
</script>

  <div class:site-grid={!isOrganization} class="mt-8">
  <form on:submit|preventDefault={save} class="rounded-2xl border border-ifa-border bg-ifa-card p-6">
    <fieldset disabled={working} class="min-w-0 space-y-5">
    <label class="block text-sm font-semibold">{isOrganization ? 'Organization site URL' : 'Public profile URL'}<span class="mt-1 block text-xs font-normal text-ifa-text-muted">/{isOrganization ? 'org' : 'e'}/{slug || 'your-name'}</span><input bind:value={slug} required minlength="3" maxlength="100" placeholder="your-name" class="mt-2 w-full rounded-xl border border-ifa-border bg-ifa-card-muted px-4 py-3 font-normal" /></label>
    <label class="block text-sm font-semibold">Display name<input bind:value={name} required maxlength="160" class="mt-2 w-full rounded-xl border border-ifa-border bg-ifa-card-muted px-4 py-3 font-normal" /></label>
    <label class="block text-sm font-semibold">Headline<input bind:value={headline} maxlength="300" class="mt-2 w-full rounded-xl border border-ifa-border bg-ifa-card-muted px-4 py-3 font-normal" /></label>
    {#if !isOrganization}
      <label class="block text-sm font-semibold">About your teaching<textarea bind:value={bio} required={published} maxlength="5000" rows="6" placeholder="Your work, teaching approach, and who you help." class="mt-2 w-full rounded-xl border border-ifa-border bg-ifa-card-muted px-4 py-3 font-normal"></textarea></label>
      <label class="block text-sm font-semibold">Areas of expertise <span class="font-normal text-ifa-text-muted">(comma separated)</span><input bind:value={expertise} placeholder="Data science, research methods, Python" class="mt-2 w-full rounded-xl border border-ifa-border bg-ifa-card-muted px-4 py-3 font-normal" /></label>
      <fieldset class="space-y-3"><legend class="text-sm font-semibold">Selected work</legend><p class="text-xs text-ifa-text-muted">Link learners to a project, publication, or portfolio.</p>
        {#each links as link, i}
          <div class="space-y-2 border-l-2 border-ifa-border pl-3">
            <label class="block text-xs font-semibold">Link title {i + 1}<input bind:value={link.label} required placeholder="Project or publication title" class="mt-1 w-full rounded-lg border border-ifa-border bg-ifa-card-muted px-3 py-2 font-normal" /></label>
            <label class="block text-xs font-semibold">Link URL {i + 1}<input type="url" bind:value={link.url} required placeholder="https://example.org/work" class="mt-1 w-full rounded-lg border border-ifa-border bg-ifa-card-muted px-3 py-2 font-normal" /></label>
            <button type="button" aria-label={`Remove work link ${i + 1}`} on:click={() => links = links.filter((_, index) => index !== i)} class="text-xs font-semibold underline">Remove</button>
          </div>
        {/each}
        <button type="button" on:click={() => links = [...links, { label: '', url: '' }]} class="rounded-lg border border-ifa-border px-3 py-2 text-xs font-bold">Add work link</button>
      </fieldset>
      <div class="grid gap-3 sm:grid-cols-2"><label class="block text-sm font-semibold">Page layout<select bind:value={profileLayout} class="mt-2 w-full border border-ifa-border bg-ifa-card-muted px-3 py-2"><option>Editorial</option><option>Minimal</option><option>Bold</option></select></label><label class="block text-sm font-semibold">Hero alignment<select bind:value={heroAlignment} class="mt-2 w-full border border-ifa-border bg-ifa-card-muted px-3 py-2"><option>Left</option><option>Center</option></select></label></div>
      <label class="flex items-center gap-2 text-sm"><input type="checkbox" bind:checked={showExpertise} />Show expertise section</label>
      <label class="flex items-center gap-2 text-sm"><input type="checkbox" bind:checked={showCourses} />Show published course catalog</label>
    {/if}
    <label class="block text-sm font-semibold">Accent color<input type="color" bind:value={accent} class="mt-2 h-12 w-20 rounded-lg border border-ifa-border bg-ifa-card-muted p-1" /></label>
    <p class="text-sm text-ifa-text-secondary">{published ? 'Published. Saving changes updates the public page.' : 'Draft. Only workspace managers can see this preview.'}</p>
    <div class="grid gap-3 sm:grid-cols-2">
      <button type="submit" value="save" class="rounded-xl bg-ifa-pine px-4 py-3 text-sm font-bold text-white disabled:opacity-50">{published ? 'Save changes' : 'Save draft'}</button>
      {#if !published}<button type="submit" value="publish" class="rounded-xl border border-ifa-pine px-4 py-3 text-sm font-bold text-ifa-pine disabled:opacity-50">Publish</button>
      {:else if !isOrganization}<button type="button" on:click={unpublish} class="rounded-xl border border-ifa-border px-4 py-3 text-sm font-bold">Unpublish profile</button>{/if}
    </div>
    </fieldset>
  </form>
  {#if !isOrganization}<aside class="profile-preview" data-layout={profileLayout.toLowerCase()} style:--preview-accent={accent}><span>Live profile preview</span><div class:center={heroAlignment === 'Center'}><p>Witforge educator</p><h2>{name || 'Your name'}</h2><h3>{headline || 'Your teaching headline'}</h3><p class="bio">{bio || 'Your educator story and credentials appear here.'}</p>{#if showExpertise && expertise}<div class="chips">{#each expertise.split(',').map((item) => item.trim()).filter(Boolean) as item}<i>{item}</i>{/each}</div>{/if}{#if links.length}<div class="chips">{#each links as link}{#if link.label}<i>{link.label}</i>{/if}{/each}</div>{/if}</div>{#if showCourses}<footer>Published courses appear below your introduction.</footer>{/if}</aside>{/if}
  </div>
  {#if isOrganization}<section class="mt-6 rounded-2xl border border-ifa-border bg-ifa-card p-6"><h2 class="font-bold">Custom domain</h2><p class="mt-1 text-xs text-ifa-text-muted">Custom domains and multi-page site controls are available only to organization workspaces.</p><div class="mt-3 flex flex-col gap-2 sm:flex-row"><input aria-label="Custom domain" bind:value={domain} placeholder="courses.example.org" class="min-w-0 flex-1 rounded-xl border border-ifa-border bg-ifa-card-muted px-4 py-3 text-sm" /><button type="button" disabled={working} on:click={addDomain} class="rounded-xl border border-ifa-border px-4 py-2.5 text-sm font-bold">Add</button></div></section>{/if}
  {#if published}<a href={`/${isOrganization ? 'org' : 'e'}/${savedSlug}`} target="_blank" rel="noreferrer" class="mt-6 inline-flex w-full justify-center rounded-xl border border-ifa-border px-4 py-3 text-sm font-bold text-ifa-pine sm:w-auto">Open published {isOrganization ? 'organization site' : 'profile'}</a>{/if}
  {#if message}<p role="status" class="mt-5 whitespace-pre-wrap rounded-xl bg-ifa-pine/10 p-4 text-sm text-ifa-pine">{message}</p>{/if}
  {#if error}<p role="alert" class="mt-5 text-sm text-red-700">{error}</p>{/if}

<style>
  .profile-preview{min-width:0;overflow-wrap:anywhere}
  .site-grid{display:grid;grid-template-columns:minmax(0,1fr) minmax(20rem,.8fr);gap:1rem}.profile-preview{position:sticky;top:6rem;min-height:36rem;padding:1.2rem;color:#222820;background:#f5f1e8;border:1px solid var(--wf-border)}.profile-preview>span{font-size:.55rem;font-weight:900;letter-spacing:.14em;text-transform:uppercase}.profile-preview>div{display:flex;min-height:27rem;flex-direction:column;justify-content:center;padding:2rem}.profile-preview>div.center{text-align:center}.profile-preview p:first-child{color:var(--preview-accent);font-size:.55rem;font-weight:900;text-transform:uppercase}.profile-preview h2{margin-top:.8rem;font-family:'Newsreader Variable';font-size:clamp(2.8rem,5vw,5rem);font-weight:430;line-height:.85}.profile-preview h3{margin-top:1rem;font-size:1rem}.profile-preview .bio{margin-top:1rem;white-space:pre-line;font-size:.65rem;line-height:1.7}.chips{display:flex;flex-wrap:wrap;gap:.35rem;margin-top:1.2rem}.chips i{padding:.4rem .55rem;border:1px solid rgba(34,40,32,.25);font-size:.55rem;font-style:normal}.profile-preview footer{padding:1rem;border-top:1px solid rgba(34,40,32,.18);font-size:.58rem}.profile-preview[data-layout='minimal'] h2{font-family:Manrope,system-ui,sans-serif;font-weight:800}.profile-preview[data-layout='bold']>div{margin-top:1rem;color:#f5f1e8;background:var(--preview-accent)}.profile-preview[data-layout='bold'] p:first-child{color:#c7f464}@media(max-width:900px){.site-grid{grid-template-columns:1fr}.profile-preview{position:static;min-height:28rem}.profile-preview>div{min-height:20rem}}@media(max-width:560px){.profile-preview>div{padding:1rem}}
</style>
