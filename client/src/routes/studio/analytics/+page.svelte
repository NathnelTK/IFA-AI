<script lang="ts">
  import { onMount } from 'svelte';
  import { analyticsApi } from '$lib/api';
  import { session } from '$lib/stores/sessionStore';
  import { RefreshCw, Users, BookOpen, CircleCheck, Activity, Banknote, Star } from 'lucide-svelte';
  let data: any = null;
  let error = '';
  let loadedWorkspace = '';
  let loading = false;
  $: workspaceId = $session.activeWorkspaceId;
  $: enrollmentMax = Math.max(...(data?.enrollmentTrend ?? []).map((point: any) => point.count), 1);
  $: if (workspaceId && workspaceId !== loadedWorkspace && !loading) void load();
  onMount(load);
  async function load() {
    if (!workspaceId) return;
    loading = true;
    error = '';
    try { data = await analyticsApi.workspace(workspaceId); loadedWorkspace = workspaceId; }
    catch (cause) { error = cause instanceof Error ? cause.message : 'Analytics could not be loaded.'; }
    finally { loading = false; }
  }
</script>

<svelte:head><title>Studio analytics · Witforge</title></svelte:head>

<main class="analytics-shell">
  <header><div><p>Educator Studio</p><h1>Analytics that explain what learners do.</h1><span>Enrollment, progress, lesson completion, engagement, revenue, and course-level performance for the active workspace.</span></div><button type="button" on:click={load} disabled={loading}><RefreshCw />{loading ? 'Refreshing…' : 'Refresh'}</button></header>
  {#if error}<p role="alert" class="mt-5 text-red-700">{error}</p>{/if}
  {#if loading && !data}<p class="loading" role="status">Loading workspace analytics…</p>{:else if data}
    <section class="metric-grid">{#each [{ label:'Enrollments', value:data.enrollments, icon:Users },{ label:'Active learners', value:data.activeLearners, icon:Activity },{ label:'Completion rate', value:`${data.completionRate}%`, icon:CircleCheck },{ label:'Average progress', value:`${data.averageProgress}%`, icon:BookOpen },{ label:'Revenue', value:`${data.revenue} ${data.currency}`, icon:Banknote },{ label:'Rating', value:data.reviewCount ? `${data.rating} / 5` : 'No reviews', icon:Star }] as metric}<article><svelte:component this={metric.icon} /><p>{metric.label}</p><strong>{metric.value}</strong></article>{/each}</section>
    {#if data.courses === 0}<section class="empty"><h2>Analytics begin with the first course draft.</h2><p>Create a course, preview it as a learner, and publish when ready. Enrollment and lesson activity will then populate this workspace automatically.</p><a href="/studio/create">Create a course</a></section>{:else}
      <div class="analytics-grid"><section class="trend"><div><h2>Enrollment trend</h2><span>Last {Math.round((new Date(data.window.end).getTime()-new Date(data.window.start).getTime())/86400000)} days</span></div>{#if data.enrollmentTrend.length}<div class="bars">{#each data.enrollmentTrend as point}<div><i style={`height:${Math.max(5, point.count / enrollmentMax * 100)}%`} title={`${point.count} enrollments`}></i><span>{new Date(point.date).toLocaleDateString(undefined,{month:'short',day:'numeric'})}</span></div>{/each}</div>{:else}<p class="no-data">No new enrollments in this period. Published courses and existing progress still appear below.</p>{/if}</section><section class="funnel"><h2>Engagement events</h2>{#if data.funnel.length}{#each data.funnel as event}<div><span>{event.eventType}</span><strong>{event.count}</strong></div>{/each}{:else}<p class="no-data">Events appear as learners discover, enroll, study, and complete courses.</p>{/if}</section></div>
      <section class="course-performance"><div><h2>Course performance</h2><span>{data.coursePerformance.length} total courses · {data.publishedReleases} releases in this period</span></div><div class="table" role="table"><div class="table-head" role="row"><span>Course</span><span>Lifecycle</span><span>Enrollments</span><span>Avg. progress</span><span>Completions</span></div>{#each data.coursePerformance as course}<div class="table-row" role="row"><strong>{course.title}</strong><span>{course.isArchived?'Archived':course.isPublished?'Published':'Draft'}</span><span>{course.enrollments}</span><span>{Math.round(course.averageProgress)}%</span><span>{course.completions} course · {course.lessonCompletions} lessons</span></div>{/each}</div></section>
    {/if}
  {/if}
</main>

<style>
  .analytics-shell{width:min(100%,94rem);margin:0 auto;padding:clamp(1rem,3vw,3rem)}header{display:flex;align-items:end;justify-content:space-between;gap:2rem;padding:2rem 0 3rem}header p{color:#176b4a;font-size:.58rem;font-weight:900;letter-spacing:.15em;text-transform:uppercase}header h1{max-width:70rem;margin:.8rem 0;font-family:'Newsreader Variable';font-size:clamp(3.2rem,6vw,7rem);font-weight:430;line-height:.84;letter-spacing:-.06em}header span{display:block;max-width:53rem;color:var(--wf-text-muted);font-size:.72rem;line-height:1.7}header button{display:flex;align-items:center;gap:.4rem;padding:.7rem .9rem;border:1px solid var(--wf-border);font-size:.62rem;font-weight:800}header button :global(svg){width:.85rem}.loading,.no-data{padding:3rem;color:var(--wf-text-muted);font-size:.68rem;text-align:center}.metric-grid{display:grid;grid-template-columns:repeat(6,1fr);gap:1px;border:1px solid var(--wf-border);background:var(--wf-border)}.metric-grid article{padding:1.1rem;background:var(--wf-surface-raised)}.metric-grid :global(svg){width:1rem;color:#176b4a}.metric-grid p{margin-top:1.5rem;color:var(--wf-text-muted);font-size:.54rem;font-weight:850;text-transform:uppercase}.metric-grid strong{display:block;margin-top:.35rem;font-size:1.35rem}.analytics-grid{display:grid;grid-template-columns:minmax(0,2fr) minmax(18rem,1fr);gap:1rem;margin-top:1rem}.trend,.funnel,.course-performance,.empty{border:1px solid var(--wf-border);background:var(--wf-surface-raised);padding:1.2rem}.trend>div:first-child,.course-performance>div:first-child{display:flex;justify-content:space-between;gap:1rem}.trend h2,.funnel h2,.course-performance h2,.empty h2{font-size:.82rem}.trend span,.course-performance>div>span{color:var(--wf-text-muted);font-size:.56rem}.bars{display:flex;height:16rem;align-items:end;gap:.35rem;margin-top:1.5rem}.bars>div{display:flex;min-width:0;flex:1;height:100%;flex-direction:column;justify-content:end;align-items:center;gap:.4rem}.bars i{display:block;width:100%;background:#c7f464}.bars span{font-size:.48rem}.funnel>div{display:flex;justify-content:space-between;padding:.75rem 0;border-bottom:1px solid var(--wf-border);font-size:.62rem}.course-performance{margin-top:1rem}.table{margin-top:1rem;overflow-x:auto}.table-head,.table-row{display:grid;grid-template-columns:minmax(15rem,2fr) repeat(4,minmax(7rem,1fr));min-width:52rem;gap:1rem;padding:.75rem;border-bottom:1px solid var(--wf-border);font-size:.6rem}.table-head{color:var(--wf-text-muted);font-weight:850;text-transform:uppercase}.table-row strong{font-size:.66rem}.empty{text-align:center;padding:5rem}.empty p{max-width:40rem;margin:1rem auto;color:var(--wf-text-muted);font-size:.68rem;line-height:1.7}.empty a{display:inline-flex;padding:.75rem 1rem;border-radius:999px;color:#17221c;background:#c7f464;font-size:.64rem;font-weight:850}@media(max-width:1100px){.metric-grid{grid-template-columns:repeat(3,1fr)}}@media(max-width:760px){header{align-items:start;flex-direction:column}.metric-grid{grid-template-columns:1fr 1fr}.analytics-grid{grid-template-columns:1fr}.analytics-shell{padding:1rem}header h1{font-size:4rem}}
</style>
