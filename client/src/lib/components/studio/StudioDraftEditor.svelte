<script lang="ts">
  import { onMount } from 'svelte';
  import { ApiError, apiErrorMessage, studioCoursesApi } from '$lib/api';
  import { session } from '$lib/stores/sessionStore';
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
  $: generating = project?.state === 'Analyzing' || project?.state === 'Generating';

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
      project = next;
      courseId = next.courseId;
      if (next.state === 'Analyzing' || next.state === 'Generating') timer = setTimeout(load, 3000);
    } catch (cause) {
      if (disposed) return;
      // Courses created before unified authoring can still be edited by course ID.
      if (!requireProject && cause instanceof ApiError && cause.status === 404) courseId = id;
      else error = apiErrorMessage(cause, 'The saved draft could not be loaded.');
    }
  }

  async function advance(action: 'approve' | 'retry' | 'analyze') {
    if (!project || dirty || busy) return;
    busy = true; error = '';
    try {
      await studioCoursesApi[action](project.id);
      if (!disposed) await load();
    } catch (cause) { error = apiErrorMessage(cause); }
    finally { busy = false; }
  }
</script>

{#if project}<h1 class="wf-display mb-4 text-3xl">{project.title}</h1>{/if}
{#if generating || project?.state === 'AwaitingApproval' || project?.state === 'Failed' || project?.state === 'Draft'}
  <div class="mb-4 flex flex-wrap items-center justify-between gap-3 rounded-xl border border-ifa-border bg-ifa-card p-4 text-sm">
    <p role="status">{project?.state === 'Analyzing' ? 'Preparing the materials for your curriculum.' : project?.state === 'Generating' ? 'Generating your draft. It is not published.' : project?.state === 'AwaitingApproval' ? 'Review the outline below before generating lessons.' : project?.state === 'Failed' ? (project.failureDetail || 'Generation stopped. Your draft is saved.') : 'Your material draft is saved and ready to analyze.'}</p>
    {#if !generating}
      <button type="button" disabled={dirty || busy} class="rounded-lg border border-ifa-border px-3 py-2 font-semibold disabled:opacity-50" on:click={() => advance(project?.state === 'Failed' ? 'retry' : project?.state === 'Draft' ? 'analyze' : 'approve')}>
        {project?.state === 'Failed' ? 'Retry generation' : project?.state === 'Draft' ? 'Analyze sources' : 'Approve outline and generate lessons'}
      </button>
    {/if}
  </div>
{/if}
{#if error}
  <div role="alert" class="mb-4 rounded-xl border border-red-200 p-4 text-sm">{error} <button type="button" class="underline" on:click={load}>Refresh draft status</button> · <a href="/studio/courses" class="underline">Back to courses</a></div>
{/if}
{#if courseId}
  <CourseEditor {courseId} refreshKey={String(project?.version ?? '')} generationActive={generating || busy} bind:dirty on:saved={(event) => { if (project && project.title !== event.detail.title) project = { ...project, title: event.detail.title }; }} />
{:else if !error}
  <p role="status" class="p-5 text-sm text-ifa-text-secondary">Opening your saved curriculum…</p>
{/if}
