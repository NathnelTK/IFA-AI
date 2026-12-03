<script lang="ts">
  import { onMount } from 'svelte';
  import { goto } from '$app/navigation';
  import { page } from '$app/stores';
  import { browser } from '$app/environment';
  import { ArrowLeft, Loader2, Plus, Trash2, X } from 'lucide-svelte';
  import { apiErrorMessage, educatorApi, researchApi, studioCoursesApi, type CourseTemplateDto, type ResearchPackageDto } from '$lib/api';
  import { session, setActiveWorkspace } from '$lib/stores/sessionStore';
  import { isWebLink } from '$lib/publicPresence';
  import AssetUploader from '$lib/components/assets/AssetUploader.svelte';
  import CourseEditor from './CourseEditor.svelte';
  import StudioDraftEditor from './StudioDraftEditor.svelte';
  import LegacyCreation from '../../../routes/studio/legacy-create/+page.svelte';
  import LegacyProject from '../../../routes/studio/[id]/+page.svelte';
  import { reveal } from '$lib/motion/premiumMotion';

  type Mode = 'Manual' | 'Materials' | 'AI';
  type MaterialModule = { id: string; title: string; sourceUrls: string; assets: Array<{ id: string; name: string }> };
  export let initialMode: Mode;
  const categories = ['Business', 'Technology', 'Design', 'Education', 'Health', 'Science', 'Humanities', 'Personal Development', 'Languages', 'General', 'Other'];
  const draftKey = `witforge.course-create-draft.v3.${$session.learnerId}.${initialMode}`;

  let mode: Mode = initialMode;
  let lastWorkspace = '';
  let savedProjectId = '';
  let uploading = new Set<string>();
  let submission: { payload: string; key: string } | null = null;
  let title = '';
  let description = '';
  let prompt = '';
  let categoryChoice = 'General';
  let customCategory = '';
  let targetAudience = 'General audience';
  let level = 'Beginner';
  let visibility = 'Private';
  let coverImageUrl = '';
  let coverAsset: { id: string; name: string } | null = null;
  let designPreset = 'WitforgeClassic';
  let objectives = '';
  let templateId = '';
  let templates: CourseTemplateDto[] = [];
  let materialModules: MaterialModule[] = [newMaterialModule(1)];
  let submitting = false;
  let error = '';
  let discoveryMessage = '';
  let discoveryHistory: Array<{ role: 'user' | 'assistant'; content: string }> = [];
  let discovering = false;
  let researchQuery = '';
  let researchSources: ResearchPackageDto['sources'] = [];
  let researchTarget = '';
  let researchStatus = '';
  let researching = false;
  let draftReady = false;

  $: draftId = $page.url.searchParams.get('draft') ?? savedProjectId;
  $: targetLinks = links(materialModules.find((module) => module.id === researchTarget)?.sourceUrls ?? '');
  $: sourceCount = new Set(materialModules.flatMap((module) => [...links(module.sourceUrls), ...module.assets.map(asset => `asset:${asset.id}`)])).size;
  $: workspaces = ($session.workspaces ?? []).filter((w) => w.status === 'Verified' && (w.role === 'Owner' || w.role === 'Admin') && w.type !== 'System');
  $: workspaceId = workspaces.find((w) => w.id === $session.activeWorkspaceId)?.id ?? (workspaces.length === 1 ? workspaces[0].id : '');
  $: if (lastWorkspace !== workspaceId) {
    lastWorkspace = workspaceId;
    materialModules = materialModules.map((module) => ({ ...module, assets: [] }));
    coverAsset = null;
    uploading = new Set();
  }

  onMount(async () => {
    if (!$session.studioFeatures.unifiedAuthoring || draftId) return;
    const saved = localStorage.getItem(draftKey);
    if (saved) {
      try {
        const draft = JSON.parse(saved);
        title = draft.title ?? ''; description = draft.description ?? ''; prompt = draft.prompt ?? '';
        categoryChoice = draft.categoryChoice ?? 'General'; customCategory = draft.customCategory ?? ''; targetAudience = draft.targetAudience ?? targetAudience;
        level = draft.level ?? level; visibility = draft.visibility ?? visibility; coverImageUrl = draft.coverImageUrl ?? ''; designPreset = draft.designPreset ?? designPreset;
        objectives = draft.objectives ?? ''; templateId = draft.templateId ?? '';
        if (draft.materialModules?.length) materialModules = draft.materialModules.map((module: MaterialModule) => ({ ...module, assets: draft.workspaceId === workspaceId ? module.assets : [] }));
        coverAsset = draft.workspaceId === workspaceId ? draft.coverAsset ?? null : null;
        submission = draft.submission ?? null;
        discoveryHistory = draft.discoveryHistory ?? [];
      } catch { localStorage.removeItem(draftKey); }
    }
    draftReady = true;
    if (mode === 'Manual') templates = await educatorApi.templates().catch(() => []);
  });

  $: if (browser && draftReady && !draftId) localStorage.setItem(draftKey, JSON.stringify({ workspaceId, title, description, prompt, categoryChoice, customCategory, targetAudience, level, visibility, coverImageUrl, coverAsset, designPreset, objectives, templateId, materialModules, discoveryHistory, submission }));

  function trackUpload(key: string, busy: boolean) {
    if (busy) uploading.add(key); else uploading.delete(key);
    uploading = new Set(uploading);
  }

  function newMaterialModule(index: number): MaterialModule {
    return { id: crypto.randomUUID(), title: `Module ${index}`, sourceUrls: '', assets: [] };
  }

  function addMaterialModule() {
    materialModules = [...materialModules, newMaterialModule(materialModules.length + 1)];
  }

  function removeMaterialModule(id: string) {
    if (materialModules.length === 1) return;
    trackUpload(id, false);
    materialModules = materialModules.filter((module) => module.id !== id);
    if (researchTarget === id) researchTarget = '';
  }

  function updateMaterialModule(id: string, patch: Partial<MaterialModule>) {
    materialModules = materialModules.map((module) => module.id === id ? { ...module, ...patch } : module);
  }

  function addAsset(moduleId: string, asset: { assetId: string; fileName: string }) {
    materialModules = materialModules.map((module) => module.id === moduleId && !module.assets.some((item) => item.id === asset.assetId)
      ? { ...module, assets: [...module.assets, { id: asset.assetId, name: asset.fileName }] }
      : module);
  }

  function changeWorkspace(event: Event) {
    setActiveWorkspace((event.currentTarget as HTMLSelectElement).value);
  }

  async function sendDiscovery() {
    const message = discoveryMessage.trim();
    if (!message || discovering) return;
    const prior = discoveryHistory;
    discoveryHistory = [...prior, { role: 'user', content: message }];
    discoveryMessage = '';
    discovering = true;
    try {
      const result = await studioCoursesApi.discovery(message, prior);
      discoveryHistory = [...discoveryHistory, { role: 'assistant', content: result.reply }];
      prompt = discoveryHistory.map((entry) => `${entry.role === 'user' ? 'Educator' : 'Discovery assistant'}: ${entry.content}`).join('\n\n');
    } catch (cause) { error = cause instanceof Error ? cause.message : 'The discovery assistant could not respond.'; }
    finally { discovering = false; }
  }

  async function findSources() {
    const topic = researchQuery.trim() || title.trim();
    if (!topic || researching) return;
    researching = true; researchStatus = ''; researchSources = [];
    try {
      const result = await researchApi.conduct(topic);
      const seen = new Set<string>();
      researchSources = result.sources.filter(source => {
        if (!isWebLink(source.url) || seen.has(source.url)) return false;
        seen.add(source.url);
        return true;
      });
      researchStatus = researchSources.length ? `${researchSources.length} results for "${topic}". Searching did not add any links.` : 'No usable links were returned. Try another topic or add your own materials.';
    }
    catch (cause) { researchStatus = apiErrorMessage(cause, 'Source suggestions could not be loaded. You can continue with your own materials.'); }
    finally { researching = false; }
  }

  function links(text: string) { return text.split('\n').map(item => item.trim()).filter(Boolean); }

  function attachSuggestedSource(moduleId: string, url: string) {
    const module = materialModules.find((item) => item.id === moduleId);
    if (!module) return;
    const urls = links(module.sourceUrls);
    if (!urls.includes(url)) {
      updateMaterialModule(moduleId, { sourceUrls: [...urls, url].join('\n') });
      researchStatus = `Link attached to ${module.title}. You can remove it from that module's source links.`;
    }
  }

  async function createCourse() {
    if (submitting || uploading.size || !workspaceId || draftId) return;
    error = '';
    if (mode === 'AI' && !prompt.trim()) {
      error = 'Use the discovery chat or provide a complete course brief.';
      return;
    }
    const modules = materialModules.map((module) => ({
      ...module,
      urls: [...new Set(links(module.sourceUrls))]
    }));
    if (mode === 'Materials' && modules.some((module) => !module.title.trim() || (!module.urls.length && !module.assets.length))) {
      error = 'Give each module a name and at least one file or source link, or remove the empty module.';
      return;
    }
    if (mode === 'Materials' && sourceCount > 20) { error = 'Use at most 20 distinct files and links in this draft.'; return; }

    submitting = true;
    try {
      const body: Parameters<typeof studioCoursesApi.create>[0] = {
        mode: mode === 'AI' ? 'Prompt' : mode === 'Manual' && templateId ? 'Template' : mode,
        workspaceId,
        title: title.trim(),
        description: description.trim(),
        prompt: prompt.trim(),
        category: categoryChoice === 'Other' ? customCategory.trim() : categoryChoice,
        targetAudience: targetAudience.trim(),
        level,
        visibility,
        coverImageUrl: coverAsset ? undefined : coverImageUrl.trim() || undefined,
        coverAssetId: coverAsset?.id,
        currency: 'ETB',
        designPreset,
        learningObjectives: objectives.split('\n').map((value) => value.trim()).filter(Boolean),
        templateId: mode === 'Manual' && templateId ? templateId : undefined,
        sourceUrls: [],
        materialModules: mode === 'Materials' ? modules.map((module) => ({ moduleKey: module.id, title: module.title.trim(), sourceUrls: module.urls, assetIds: module.assets.map((asset) => asset.id) })) : []
      };
      const payload = JSON.stringify(body);
      if (submission?.payload !== payload) submission = { payload, key: crypto.randomUUID() };
      const created = await studioCoursesApi.create({ ...body, clientRequestId: submission.key });
      draftReady = false;
      savedProjectId = created.id;
      const url = new URL($page.url);
      url.searchParams.set('draft', created.id);
      localStorage.removeItem(draftKey);
      await goto(url, { replaceState: true });
    } catch (cause) {
      error = apiErrorMessage(cause, 'The course draft could not be created.');
    } finally {
      submitting = false;
    }
  }
</script>

<svelte:head><title>Create course · Witforge Studio</title></svelte:head>

{#if !$session.studioFeatures.unifiedAuthoring}
  {#if mode === 'Materials' && !draftId}
    <aside class="mx-auto mb-4 max-w-5xl rounded-xl border border-ifa-border bg-ifa-card p-4 text-sm" role="note">
      <strong>Legacy material workflow.</strong> {$session.studioFeatures.assetUploads ? 'Uploads are configured, but module-based authoring is disabled. An administrator must enable unified Studio authoring to use uploaded files here.' : 'Module file uploads are not available on this installation.'} This form accepts public links.
    </aside>
  {/if}
  {#if draftId}<LegacyProject />{:else}<LegacyCreation />{/if}
{:else}
<div class="create-shell">
  <a href={draftId ? '/studio/courses' : '/studio/create'} class="mb-5 inline-flex items-center gap-2 text-sm font-semibold text-ifa-text-secondary hover:text-ifa-pine"><ArrowLeft class="h-4 w-4" />{draftId ? 'Back to courses' : 'Choose another creation method'}</a>
  {#if draftId}
    {#key draftId}<StudioDraftEditor id={draftId} requireProject />{/key}
  {:else}
    <header class="mb-6" use:reveal>
      <p class="wf-kicker">{mode === 'Manual' ? 'Manual creation' : mode === 'Materials' ? 'Material-based creation' : 'AI-assisted creation'}</p>
      <h1 class="wf-display create-title">{mode === 'Manual' ? 'Build every learning moment.' : mode === 'Materials' ? 'Turn source material into structure.' : 'Develop the idea before the blueprint.'}</h1>
      <p class="create-intro">{mode === 'Manual' ? 'Define metadata, objectives, and a starting structure, then use the visual block editor for lessons and assessments.' : mode === 'Materials' ? 'Organize raw files, videos, images, papers, and links by module. Research and source validation happen inside this workflow.' : 'Use a guided discovery conversation to clarify audience, outcomes, evidence, delivery, and assessment before generating an editable blueprint.'}</p>

    </header>
    <CourseEditor courseId="">
      <svelte:fragment slot="setup">
      {#if workspaces.length === 0}
        <div class="p-5 text-sm" role="status">
          <p>Creating a course requires owner or admin access to a verified teaching workspace. Assigned instructors can still edit their existing courses.</p>
          <a class="mt-3 inline-block font-bold underline" href={($session.workspaces ?? []).some((w) => w.status === 'Verified') ? '/studio/courses' : '/apply/educator'}>{($session.workspaces ?? []).some((w) => w.status === 'Verified') ? 'View assigned courses' : 'View educator verification'}</a>
        </div>
      {:else}
      <form class="create-form" on:submit|preventDefault={createCourse}>
        <fieldset disabled={submitting} class="min-w-0 space-y-5">
        <div class="grid gap-5 sm:grid-cols-2">
          {#if workspaces.length > 1}<label class="text-sm font-semibold">Teaching workspace <span class="font-normal text-ifa-text-muted">(owns this course)</span>
            <select value={workspaceId} on:change={changeWorkspace} disabled={uploading.size > 0} required class="mt-2 w-full rounded-xl border border-ifa-border bg-ifa-card-muted px-4 py-3 font-normal">
              <option disabled value="">Select a teaching workspace</option>
              {#each workspaces as workspace}
                <option value={workspace.id}>{workspace.name}</option>
              {/each}
            </select>
          </label>{:else}<div class="border border-ifa-border bg-ifa-card-muted p-3 text-xs"><strong class="block text-ifa-text-primary">{workspaces[0].name}</strong><span class="mt-1 block text-ifa-text-muted">This course belongs to your {workspaces[0].type === 'Individual' ? 'individual teaching workspace' : 'organization'}.</span></div>{/if}
          <label class="text-sm font-semibold">Category
            <select bind:value={categoryChoice} class="mt-2 w-full rounded-xl border border-ifa-border bg-ifa-card-muted px-4 py-3 font-normal">{#each categories as item}<option value={item}>{item}</option>{/each}</select>
          </label>
        </div>
        {#if categoryChoice === 'Other'}<label class="block text-sm font-semibold">Custom category<input bind:value={customCategory} maxlength="100" required placeholder="Describe the subject area" class="mt-2 w-full rounded-xl border border-ifa-border bg-ifa-card-muted px-4 py-3 font-normal" /><span class="mt-1 block text-xs font-normal text-ifa-text-muted">Custom categories are recorded for future taxonomy expansion.</span></label>{/if}

        {#if mode === 'Manual'}
          <label class="block text-sm font-semibold">Starting template <span class="font-normal text-ifa-text-muted">(optional)</span>
            <select bind:value={templateId} class="mt-2 w-full rounded-xl border border-ifa-border bg-ifa-card-muted px-4 py-3 font-normal">
              <option value="">Blank course</option>
              {#each templates as template}<option value={template.id}>{template.title} · {template.category}</option>{/each}
            </select>
          </label>
        {/if}

        <label class="block text-sm font-semibold">Course title <span class="font-normal text-ifa-text-muted">{mode === 'AI' ? '(AI can propose one)' : ''}</span>
          <input bind:value={title} maxlength="200" required={mode !== 'AI'} class="mt-2 w-full rounded-xl border border-ifa-border bg-ifa-card-muted px-4 py-3 font-normal" />
        </label>
        <label class="block text-sm font-semibold">Description
          <textarea bind:value={description} maxlength="2000" rows="3" class="mt-2 w-full rounded-xl border border-ifa-border bg-ifa-card-muted px-4 py-3 font-normal"></textarea>
        </label>
        <div class="grid gap-5 sm:grid-cols-2"><label class="text-sm font-semibold">Difficulty<select bind:value={level} class="mt-2 w-full border border-ifa-border bg-ifa-card-muted px-4 py-3 font-normal"><option>Beginner</option><option>Intermediate</option><option>Advanced</option><option>All Levels</option></select></label><label class="text-sm font-semibold">Visibility<select bind:value={visibility} class="mt-2 w-full border border-ifa-border bg-ifa-card-muted px-4 py-3 font-normal"><option>Private</option><option>Unlisted</option><option>Public</option></select></label></div>
        <label class="block text-sm font-semibold">External cover image URL <span class="font-normal text-ifa-text-muted">(optional)</span><input type="url" bind:value={coverImageUrl} maxlength="2000" placeholder="https://…" class="mt-2 w-full border border-ifa-border bg-ifa-card-muted px-4 py-3 font-normal" /></label>
        {#if workspaceId && $session.studioFeatures.assetUploads}{#key workspaceId}<AssetUploader purpose="CourseCover" {workspaceId} accept="image/jpeg,image/png,image/webp" label="Or upload a course cover" on:busy={(event) => trackUpload('cover', event.detail)} on:complete={(event) => coverAsset = { id: event.detail.assetId, name: event.detail.fileName }} />{/key}{/if}
        {#if coverAsset}<p class="text-xs text-ifa-text-secondary">Cover ready: {coverAsset.name} <button type="button" class="underline" on:click={() => coverAsset = null}>Remove cover</button></p>{/if}
        <label class="block text-sm font-semibold">Starting course design<select bind:value={designPreset} class="mt-2 w-full border border-ifa-border bg-ifa-card-muted px-4 py-3 font-normal"><option value="WitforgeClassic">Witforge Classic · familiar course layout</option><option value="EditorialForest">Editorial Forest · focused long-form reading</option><option value="SidebarStudio">Sidebar Studio · persistent lesson navigation</option><option value="PresentationBold">Presentation Bold · large visual lesson stage</option></select><span class="mt-1 block text-xs font-normal text-ifa-text-muted">This design is applied to the generated course immediately and can be refined later in Canvas Studio.</span></label>

        {#if mode === 'AI'}
          <section class="space-y-3 border border-ifa-border bg-ifa-card-muted p-4" aria-labelledby="discovery-heading"><div><h2 id="discovery-heading" class="text-sm font-bold">AI discovery conversation</h2><p class="mt-1 text-xs text-ifa-text-muted">The assistant asks about audience, outcomes, depth, assessment, sources, and accessibility before generating anything.</p></div>{#if discoveryHistory.length}<div class="max-h-72 space-y-2 overflow-auto" aria-live="polite">{#each discoveryHistory as entry}<div class={`max-w-[90%] p-3 text-xs leading-6 ${entry.role === 'user' ? 'ml-auto bg-ifa-pine text-white' : 'border border-ifa-border bg-ifa-card text-ifa-text-secondary'}`}><strong class="block text-[10px] uppercase tracking-wide">{entry.role === 'user' ? 'You' : 'Discovery assistant'}</strong>{entry.content}</div>{/each}</div>{/if}<div class="flex gap-2"><textarea bind:value={discoveryMessage} rows="3" maxlength="4000" placeholder="I want to teach…" class="min-w-0 flex-1 border border-ifa-border bg-ifa-card px-3 py-2 text-sm"></textarea><button type="button" on:click={sendDiscovery} disabled={discovering || !discoveryMessage.trim()} class="self-end rounded-lg border border-ifa-border px-3 py-2 text-xs font-bold">{discovering ? 'Thinking…' : 'Send'}</button></div></section>
          <label class="block text-sm font-semibold">Blueprint brief <span class="font-normal text-ifa-text-muted">(editable)</span><textarea bind:value={prompt} maxlength="8000" rows="8" required class="mt-2 w-full rounded-xl border border-ifa-border bg-ifa-card-muted px-4 py-3 font-normal" placeholder="The discovery conversation builds this brief. You can also write it directly."></textarea></label>
        {/if}

        {#if mode === 'Materials'}
          <section class="space-y-3" aria-labelledby="module-builder-heading">
            <div class="flex flex-wrap items-end justify-between gap-3"><div><h2 id="module-builder-heading" class="text-sm font-bold">Material module builder</h2><p class="mt-1 text-xs text-ifa-text-muted">{$session.studioFeatures.assetUploads ? 'Choose multiple files per module: PDF, DOCX, PPTX, text, Markdown, VTT, MP4, WebM, JPEG, PNG or WebP. Raw video and images without extracted text are lesson resources, not evidence.' : 'File uploads are not enabled on this installation. You can still add public source links.'}</p><p class="mt-1 text-xs">{sourceCount} of 20 distinct sources selected across modules.</p></div><button type="button" on:click={addMaterialModule} disabled={materialModules.length >= 30} class="inline-flex items-center gap-1 rounded-lg border border-ifa-border px-3 py-2 text-xs font-bold"><Plus class="h-3.5 w-3.5" />Add module</button></div>
            {#each materialModules as materialModule, index (materialModule.id)}
              <article class="space-y-3 border border-ifa-border bg-ifa-card-muted p-4">
                <div class="flex items-center gap-2"><input aria-label={`Module ${index + 1} title`} value={materialModule.title} on:input={(event) => updateMaterialModule(materialModule.id, { title: (event.currentTarget as HTMLInputElement).value })} maxlength="200" class="min-w-0 flex-1 border border-ifa-border bg-ifa-card px-3 py-2 text-sm font-bold" /><button type="button" on:click={() => removeMaterialModule(materialModule.id)} disabled={materialModules.length === 1} aria-label={`Remove ${materialModule.title}`} class="p-2 text-red-700 disabled:opacity-30"><Trash2 class="h-4 w-4" /></button></div>
                <label class="block text-xs font-semibold">Websites, papers, and YouTube URLs <span class="font-normal text-ifa-text-muted">(one per line)</span><textarea value={materialModule.sourceUrls} on:input={(event) => updateMaterialModule(materialModule.id, { sourceUrls: (event.currentTarget as HTMLTextAreaElement).value })} rows="3" class="mt-2 w-full border border-ifa-border bg-ifa-card px-3 py-2 font-normal" placeholder="https://…"></textarea></label>
                {#if workspaceId && $session.studioFeatures.assetUploads}{#key workspaceId}<AssetUploader purpose="CourseMaterial" {workspaceId} label={`Add files to ${materialModule.title}`} on:busy={(event) => trackUpload(materialModule.id, event.detail)} on:complete={(event) => addAsset(materialModule.id, event.detail)} />{/key}{/if}
                {#if materialModule.assets.length}<div class="flex flex-wrap gap-2">{#each materialModule.assets as asset}<span class="inline-flex items-center gap-1 rounded-full bg-ifa-card px-3 py-1 text-xs">{asset.name}<button type="button" aria-label={`Remove ${asset.name}`} on:click={() => updateMaterialModule(materialModule.id, { assets: materialModule.assets.filter((item) => item.id !== asset.id) })}><X class="h-3 w-3" /></button></span>{/each}</div>{/if}
              </article>
            {/each}
          </section>
          <details class="space-y-3 border border-ifa-border bg-ifa-card-muted p-4">
            <summary class="cursor-pointer text-sm font-bold">Find supporting sources (optional)</summary>
            <p class="text-xs text-ifa-text-secondary">Search the research tool here without leaving your draft. Nothing from a search goes into the course until you attach it to a module.</p>
            <div class="flex flex-wrap items-end gap-2">
              <label class="min-w-0 flex-1 text-xs font-semibold">Research topic<input bind:value={researchQuery} maxlength="2000" placeholder={title || 'Topic or research question'} on:keydown={(event) => { if (event.key === 'Enter') { event.preventDefault(); void findSources(); } }} class="mt-1 w-full border border-ifa-border bg-ifa-card px-3 py-2 text-sm" /></label>
              <button type="button" on:click={findSources} disabled={researching || !(researchQuery.trim() || title.trim())} class="border border-ifa-border px-3 py-2 text-xs font-bold">{researching ? 'Searching...' : 'Find sources'}</button>
            </div>
            {#if researchStatus}<p role="status" class="text-xs">{researchStatus}</p>{/if}
            {#if researchSources.length}
              <label class="block text-xs font-semibold">Destination module<select bind:value={researchTarget} class="mt-1 block w-full border border-ifa-border bg-ifa-card px-3 py-2"><option value="">Choose a module</option>{#each materialModules as module}<option value={module.id}>{module.title}</option>{/each}</select></label>
              {#each researchSources as source (source.url)}
                <article class="space-y-1 border-l-2 border-ifa-border pl-3 text-xs">
                  <p class="text-ifa-text-muted">{[source.sourceType, source.authors, source.publishedYear].filter(Boolean).join(' · ')}</p>
                  <a href={source.url} target="_blank" rel="noreferrer" class="break-words font-bold underline">{source.title || source.url}</a>
                  {#if source.snippet}<p class="text-ifa-text-secondary">{source.snippet.slice(0, 400)}{source.snippet.length > 400 ? '...' : ''}</p>{/if}
                  <button type="button" disabled={!researchTarget || targetLinks.includes(source.url)} on:click={() => attachSuggestedSource(researchTarget, source.url)} aria-label={`Attach ${source.title || source.url}`} class="block rounded border border-ifa-border px-2 py-1 font-semibold disabled:opacity-50">{targetLinks.includes(source.url) ? 'Attached to this module' : 'Attach to module'}</button>
                </article>
              {/each}
            {/if}
          </details>
        {/if}

        <div class="grid gap-5 sm:grid-cols-2">
          <label class="text-sm font-semibold">Target audience
            <select bind:value={targetAudience} class="mt-2 w-full rounded-xl border border-ifa-border bg-ifa-card-muted px-4 py-3 font-normal"><option>General audience</option><option>Children (8–12)</option><option>Teen learners (13–17)</option><option>University students</option><option>Working professionals</option><option>Career changers</option><option>Educators and trainers</option><option>Advanced specialists</option></select>
          </label>
          <label class="text-sm font-semibold">Learning objectives <span class="font-normal text-ifa-text-muted">(one per line)</span>
            <textarea bind:value={objectives} rows="4" class="mt-2 w-full rounded-xl border border-ifa-border bg-ifa-card-muted px-4 py-3 font-normal"></textarea>
          </label>
        </div>

        {#if error}<p role="alert" class="rounded-xl border border-red-200 bg-red-50 p-3 text-sm text-red-800">{error}</p>{/if}
        <button disabled={submitting || uploading.size > 0 || !workspaceId} class="create-submit">
          {#if submitting}<Loader2 class="h-4 w-4 animate-spin" />{/if}
          {uploading.size ? 'Waiting for uploads…' : submitting ? 'Saving draft…' : mode === 'Materials' ? 'Save draft and analyze sources' : mode === 'AI' ? 'Generate curriculum draft' : 'Start editing curriculum'}
        </button>
        </fieldset>
      </form>
      {/if}
      </svelte:fragment>
    </CourseEditor>
  {/if}
</div>
{/if}

<style>
  .create-shell { width: min(100%, 80rem); margin: 0 auto; padding: clamp(1rem, 2vw, 2rem); }
  .create-title { max-width: 64rem; margin: 1rem 0 .7rem; font-size: clamp(2.8rem, 5vw, 6.2rem); font-weight: 430; line-height: .96; letter-spacing: -.055em; }
  .create-intro { max-width: 56rem; color: var(--wf-text-muted); font-size: .875rem; line-height: 1.6; }
  .create-form { padding: clamp(1rem, 3vw, 2.6rem); }
  .create-submit { display: inline-flex; align-items: center; gap: .55rem; min-height: 2.9rem; padding: 0 1.15rem; border-radius: 999px; color: #17221c; background: #c7f464; font-size: .875rem; font-weight: 800; }
  .create-submit:disabled { opacity: .55; }
</style>
