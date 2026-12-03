<script lang="ts">
  import { onMount } from 'svelte';
  import { ApiError, apiErrorMessage, educatorApi, studioCoursesApi, type CourseDetailDto, type MaterialDecision } from '$lib/api';
  import { session } from '$lib/stores/sessionStore';
  import { isWebLink } from '$lib/publicPresence';
  import CourseEditor from './CourseEditor.svelte';

  export let id: string;
  export let requireProject = false;

  let project: Awaited<ReturnType<typeof studioCoursesApi.status>> | null = null;
  let courseId = '';
  let error = '';
  let dirty = false;
  let busy = false;
  let disposed = false;
  let timer: ReturnType<typeof setTimeout>;
  let decisions: Record<string, MaterialDecision> = {};
  let savedModules: CourseDetailDto['modules'] = [];
  let edit: { id: string; title: string; summary: string } | null = null;
  $: generating = ['Analyzing', 'BuildingOutline', 'Generating'].includes(project?.state ?? '');
  $: review = project?.sourceReview;
  $: ready = review && review.conflicts.every(c => decisions[c.id]?.resolution === 'Keep' || c.sourceIds.includes(decisions[c.id]?.excludeSourceId ?? ''));
  $: materialEditable = project?.mode !== 'Materials' || (!review && ['Reviewing', 'PublishReady', 'Published'].includes(project.state));

  onMount(() => {
    if ($session.studioFeatures.unifiedAuthoring) void load();
    else courseId = id;
    return () => { disposed = true; clearTimeout(timer); };
  });

  async function load() {
    clearTimeout(timer);
    error = '';
    try {
      const next = await studioCoursesApi.status(id);
      if (disposed) return;
      if (project?.version !== next.version) { decisions = {}; edit = null; }
      project = next;
      courseId = next.courseId;
      if (['Analyzing', 'BuildingOutline', 'Generating'].includes(next.state)) timer = setTimeout(load, 3000);
    } catch (cause) {
      if (disposed) return;
      // Courses created before unified authoring can still be edited by course ID.
      if (!requireProject && cause instanceof ApiError && cause.status === 404) courseId = id;
      else error = apiErrorMessage(cause, 'The saved draft could not be loaded.');
    }
  }

  async function advance(action: 'approve' | 'retry' | 'analyze') {
    if (!project || dirty || busy || review || edit) return;
    busy = true; error = '';
    try {
      await studioCoursesApi[action](project.id);
      if (!disposed) await load();
    } catch (cause) { error = apiErrorMessage(cause); }
    finally { busy = false; }
  }

  function choose(id: string, value: string) {
    const { [id]: prior, ...others } = decisions;
    decisions = value === 'Keep' || value === 'Exclude' ? { ...others, [id]: { conflictId: id, resolution: value } } : others;
  }

  async function submitReview() {
    if (!project || !review || !ready || busy) return;
    busy = true; error = '';
    try {
      await studioCoursesApi.reviewMaterials(project.id, project.version, review.conflicts.map(c => decisions[c.id]));
      if (!disposed) await load();
    } catch (cause) { error = apiErrorMessage(cause, 'The source review could not be saved.'); }
    finally { busy = false; }
  }

  async function saveOutlineEdit() {
    if (!edit || !edit.title.trim() || busy || project?.state !== 'AwaitingApproval') return;
    busy = true; error = '';
    try {
      await educatorApi.updateModule(courseId, edit.id, { title: edit.title.trim(), description: edit.summary.trim() });
      edit = null;
      if (!disposed) await load();
    } catch (cause) { error = apiErrorMessage(cause, 'The outline change could not be saved.'); }
    finally { busy = false; }
  }
</script>

{#if project}<h1 class="wf-display mb-4 text-3xl">{project.title}</h1>{/if}
{#if review}
  <section class="review-panel" aria-labelledby="review-heading">
    <h2 id="review-heading" class="text-xl font-bold">Review material sources</h2>
    <p>{review.sources.filter(s => s.included && s.status === 'Extracted').length} sources with extracted text; {review.sources.filter(s => s.status === 'ReferenceOnly').length} resources without text. Only extracted text is used as evidence.</p>
    <details><summary class="cursor-pointer font-semibold">Inspect selected materials</summary><ul class="mt-2 list-disc pl-5">{#each review.sources as source}<li><strong>{source.title || source.url}</strong> ({source.type}): {source.status === 'ReferenceOnly' ? 'Lesson resource only' : source.included ? 'Extracted evidence' : 'Excluded'}</li>{/each}</ul></details>
    {#if review.existingOutline}
      <p>This saved outline predates source review. Acknowledge findings to keep its sources and edits. To exclude a source, start a <a class="underline" href="/studio/create/materials">new material draft</a>; this outline will not be overwritten.</p>
    {:else if review.conflicts.length}
      <p>Compare the cited materials before choosing a decision. Excluding a source removes it from every module in this draft. Modules left without materials are omitted.</p>
    {:else}<p>No conflicts were reported in the extracted text. The outline has not been generated.</p>{/if}
    <form on:submit|preventDefault={submitReview}>
      <fieldset disabled={busy} class="space-y-4">
        {#each review.conflicts as finding, index (finding.id)}
          <article class="space-y-3 border-l-2 border-ifa-pine pl-4">
            <h3 class="text-sm font-bold">Finding {index + 1}: {finding.kind}</h3><p>{finding.explanation}</p>
            {#each review.sources.filter(s => finding.sourceIds.includes(s.id)) as source (source.id)}
              <details class="rounded border border-ifa-border bg-ifa-card-muted px-3 py-2">
                <summary class="cursor-pointer font-semibold">{source.title || source.url} · {source.type}</summary>
                {#if isWebLink(source.url) || /^\/api\/assets\/[a-f0-9-]{36}\/download$/i.test(source.url)}<p class="my-2"><a href={source.url} target="_blank" rel="noreferrer" class="break-all underline">Open original: {source.url}</a></p>{/if}
                {#if source.excerpt}<p class="text-xs text-ifa-text-muted">Extracted text shown to the analyzer (up to 4,000 characters)</p><blockquote class="mt-1 max-h-52 overflow-y-auto whitespace-pre-wrap break-words">{source.excerpt}</blockquote>{/if}
              </details>
            {/each}
            {#if finding.suggestedResolutions.length}<details><summary class="cursor-pointer">Analyzer suggestions (not applied)</summary><ul class="list-disc pl-5">{#each finding.suggestedResolutions as suggestion}<li>{suggestion}</li>{/each}</ul></details>{/if}
            <label>Decision for finding {index + 1}<select value={decisions[finding.id]?.resolution ?? ''} on:change={(event) => choose(finding.id, event.currentTarget.value)} required><option value="">Choose a decision</option><option value="Keep">Keep the cited sources</option>{#if !review.existingOutline}<option value="Exclude">Exclude one cited source</option>{/if}</select></label>
            {#if decisions[finding.id]?.resolution === 'Exclude'}
              <label>Source to exclude<select required value={decisions[finding.id].excludeSourceId ?? ''} on:change={(event) => decisions = { ...decisions, [finding.id]: { ...decisions[finding.id], excludeSourceId: event.currentTarget.value } }}><option value="">Choose the source to exclude</option>{#each review.sources.filter(s => finding.sourceIds.includes(s.id)) as source}<option value={source.id}>{source.title} ({source.url})</option>{/each}</select></label>
            {:else if decisions[finding.id]?.resolution === 'Keep' && !review.existingOutline}
              <label>Teaching note (optional)<textarea maxlength="500" rows="2" placeholder="How should these sources be presented together?" bind:value={decisions[finding.id].note}></textarea></label>
            {/if}
          </article>
        {/each}
        <button disabled={!ready || busy} class="review-action">{review.existingOutline ? 'Save source decisions' : 'Generate outline from reviewed sources'}</button>
      </fieldset>
    </form>
  </section>
{:else if project?.state === 'AwaitingApproval' && project.outline?.length}
  <section class="review-panel" aria-labelledby="outline-heading">
    <h2 id="outline-heading" class="text-xl font-bold">Outline preview</h2><p>Review the module order and topics. Approving generates draft lessons; it does not publish the course.</p>
    <ol class="space-y-3">
      {#each project.outline as module (module.id)}
        <li class="border-l-2 border-ifa-border pl-3">
          {#if edit?.id === module.id && edit}
            <form class="space-y-2" on:submit|preventDefault={saveOutlineEdit}>
              <label>Module title<input maxlength="200" required bind:value={edit.title} /></label><label>Module summary<textarea maxlength="2000" rows="2" bind:value={edit.summary}></textarea></label>
              <button disabled={busy || !edit.title.trim()} class="review-action">Save outline change</button> <button type="button" disabled={busy} on:click={() => edit = null} class="underline">Cancel</button>
            </form>
          {:else}
            <h3 class="text-sm font-bold">{module.moduleNumber}. {module.title}</h3><p>{module.summary}</p>
            {#if module.sourceCount != null}<p class="text-xs text-ifa-text-muted">{module.sourceCount} assigned source(s)</p>{/if}
            {#if module.topics.length || module.resources.length}<ul class="list-disc pl-5">{#each [...module.topics, ...module.resources] as topic}<li>{topic}</li>{/each}</ul>{/if}
            {#if project.mode === 'Materials'}<button type="button" class="text-xs font-semibold underline" disabled={busy || !!edit} on:click={() => edit = { id: module.id, title: module.title, summary: module.summary }}>Edit outline module</button>{/if}
          {/if}
        </li>
      {/each}
    </ol>
    <button type="button" class="review-action" disabled={busy || dirty || !!edit} on:click={() => advance('approve')}>Approve outline and generate lessons</button>
  </section>
{:else if generating || project?.state === 'AwaitingApproval' || project?.state === 'Failed' || project?.state === 'Draft'}
  <div class="mb-4 flex flex-wrap items-center justify-between gap-3 rounded-xl border border-ifa-border bg-ifa-card p-4 text-sm">
    <p role="status">{project?.state === 'Analyzing' ? 'Preparing and analyzing your selected materials.' : project?.state === 'BuildingOutline' ? 'Building an outline from the reviewed sources. No lessons will be generated until you approve it.' : project?.state === 'Generating' ? 'Generating your draft. It is not published.' : project?.state === 'AwaitingApproval' ? 'Review the outline below before generating lessons.' : project?.state === 'Failed' ? (project.failureDetail || 'Processing stopped. Your draft is saved.') : 'Your material draft is saved and ready to analyze.'}</p>
    {#if !generating && !(project?.mode === 'Materials' && project.state === 'AwaitingApproval')}
      <button type="button" disabled={dirty || busy} class="rounded-lg border border-ifa-border px-3 py-2 font-semibold disabled:opacity-50" on:click={() => advance(project?.state === 'Failed' ? 'retry' : project?.state === 'Draft' ? 'analyze' : 'approve')}>
        {project?.state === 'Failed' ? 'Retry failed step' : project?.state === 'Draft' ? 'Analyze sources' : 'Approve outline and generate lessons'}
      </button>
    {/if}
  </div>
{:else if project?.mode === 'Materials' && materialEditable && !project.isPublished}
  <section class="review-panel" aria-label="Publication decision">
    <h2 class="text-lg font-bold">Ready for educator review</h2><p>Review and preview the saved lessons below. Leave the course as a draft or use Publish when you are ready. Nothing is published automatically.</p>
    {#if savedModules.length}<details><summary class="cursor-pointer font-semibold">Preview saved outline</summary><ol class="mt-2 list-decimal space-y-2 pl-5">{#each savedModules as module}<li><strong>{module.title}</strong><p>{module.summary}</p>{#if module.lessons?.length}<ul class="list-disc pl-5">{#each module.lessons as lesson}<li>{lesson.title}</li>{/each}</ul>{/if}</li>{/each}</ol></details>{/if}
    <a class="font-semibold underline" href="/studio/courses">Keep as draft and return to courses</a>
  </section>
{/if}
{#if error}
  <div role="alert" class="mb-4 rounded-xl border border-red-200 p-4 text-sm">{error} <button type="button" class="underline" on:click={load}>Refresh draft status</button> · <a href="/studio/courses" class="underline">Back to courses</a></div>
{/if}
{#if courseId && materialEditable}
  <CourseEditor {courseId} refreshKey={String(project?.version ?? '')} generationActive={generating || busy} bind:dirty on:saved={(event) => { savedModules = event.detail.modules ?? []; if (project) project = { ...project, title: event.detail.title, isPublished: event.detail.isPublished === true }; }} />
{:else if !project && !error}
  <p role="status" class="p-5 text-sm text-ifa-text-secondary">Opening your saved curriculum…</p>
{/if}

<style>
  .review-panel { margin-bottom: 1rem; padding: clamp(1rem, 3vw, 2rem); border: 1px solid var(--wf-border); background: var(--wf-surface-raised); font-size: .875rem; }
  .review-panel > * + * { margin-top: .8rem; }
  .review-panel label { display: block; font-size: .8rem; font-weight: 600; }
  .review-panel select, .review-panel input, .review-panel textarea { display: block; width: 100%; min-width: 0; max-width: 42rem; margin-top: .25rem; padding: .5rem; border: 1px solid var(--wf-border); border-radius: .35rem; background: var(--wf-surface-muted); color: inherit; font-weight: 400; }
  .review-action { padding: .6rem 1rem; border: 1px solid currentColor; border-radius: .5rem; font-weight: 700; }
  .review-action:disabled { opacity: .5; }
</style>
