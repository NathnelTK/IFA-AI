<script lang="ts">
  import { UserPlus, Trash2, Copy, Link2 } from 'lucide-svelte';
  import { apiErrorMessage, studioCoursesApi, workspacesApi } from '$lib/api';
  import { session } from '$lib/stores/sessionStore';
  import { managedPresenceKind } from '$lib/publicPresence';
  import StatusBadge from '$lib/components/ui/StatusBadge.svelte';

  let members: any[] = [];
  let pending: any[] = [];
  let email = '';
  let role: 'Admin' | 'Instructor' = 'Instructor';
  let customMessage = '';
  let selectedCourseIds: string[] = [];
  let workspaceCourses: Array<{ courseId: string; title: string }> = [];
  let shareUrl = '';
  let error = '';
  let loading = true;
  let inviting = false;
  $: workspace = $session.workspaces?.find((item) => item.id === $session.activeWorkspaceId);
  $: isOrganization = workspace?.type === 'Organization';
  $: workspaceId = managedPresenceKind(workspace) === 'Organization' ? workspace?.id : undefined;
  $: switchWorkspace(workspaceId);

  function switchWorkspace(id?: string) {
    members = []; pending = []; workspaceCourses = []; selectedCourseIds = [];
    email = customMessage = shareUrl = error = ''; role = 'Instructor'; inviting = false;
    void load(id);
  }

  async function load(id?: string) {
    if (!id) { loading = false; return; }
    loading = true;
    try {
      const [result, courses] = await Promise.all([workspacesApi.members(id), studioCoursesApi.list(id)]);
      if (id !== workspaceId) return;
      members = result.members;
      pending = result.pendingInvitations;
      workspaceCourses = courses.map((course) => ({ courseId: course.courseId, title: course.title }));
    } catch (cause) {
      if (id === workspaceId) error = apiErrorMessage(cause, 'Team members could not be loaded.');
    } finally { if (id === workspaceId) loading = false; }
  }

  async function invite() {
    const id = workspaceId;
    if (!id || inviting) return;
    inviting = true;
    error = '';
    try {
      const invitation = await workspacesApi.invite(id, {
        email: email.trim(),
        role,
        customMessage: customMessage.trim(),
        courseIds: role === 'Instructor' ? selectedCourseIds : []
      });
      if (id !== workspaceId) return;
      shareUrl = `${location.origin}${invitation.inviteUrl}`;
      email = '';
      customMessage = '';
      selectedCourseIds = [];
      await load(id);
    } catch (cause) { if (id === workspaceId) error = apiErrorMessage(cause, 'Invitation failed.'); }
    finally { if (id === workspaceId) inviting = false; }
  }

  async function remove(id: string) {
    if (!workspaceId || !confirm('Remove this workspace member and their course assignments?')) return;
    const target = workspaceId;
    try {
      await workspacesApi.revokeMember(target, id);
      if (target === workspaceId) await load(target);
    } catch (cause) { if (target === workspaceId) error = apiErrorMessage(cause, 'Team member could not be removed.'); }
  }

  function toggleCourse(courseId: string) {
    selectedCourseIds = selectedCourseIds.includes(courseId)
      ? selectedCourseIds.filter((id) => id !== courseId)
      : [...selectedCourseIds, courseId];
  }

  async function copyShareLink() {
    await navigator.clipboard.writeText(shareUrl);
  }
</script>

<svelte:head><title>Studio team · Witforge</title></svelte:head>

<main class="mx-auto max-w-5xl px-4 py-8 sm:px-6">
  <p class="text-xs font-bold uppercase tracking-[0.18em] text-ifa-pine">Studio</p>
  <h1 class="mt-2 text-3xl font-bold">Team</h1>
  <p class="mt-2 text-sm text-ifa-text-secondary">Organization owners and admins can invite instructors without changing account-wide capabilities.</p>

  {#if !isOrganization}
    <section class="mt-8 rounded-2xl border border-ifa-border bg-ifa-card p-8"><h2 class="text-xl font-bold text-ifa-text-primary">Team management is for organizations</h2><p class="mt-2 max-w-xl text-sm leading-7 text-ifa-text-secondary">Solo educator workspaces keep ownership simple. Create or join a verified organization workspace to invite admins and course-scoped instructors.</p></section>
  {:else if !workspaceId}
    <p class="mt-8 text-sm text-ifa-text-secondary">Only owners and admins of a verified organization can manage its team.</p>
  {:else}
  <form on:submit|preventDefault={invite} class="mt-8 grid gap-4 rounded-2xl border border-ifa-border bg-ifa-card p-5 md:grid-cols-2">
    <label class="text-xs font-semibold text-ifa-text-secondary">Invitee email<input type="email" bind:value={email} required placeholder="instructor@example.com" class="mt-1 w-full rounded-xl border border-ifa-border bg-ifa-card-muted px-4 py-3 text-sm" /></label>
    <label class="text-xs font-semibold text-ifa-text-secondary">Role<select bind:value={role} class="mt-1 w-full rounded-xl border border-ifa-border bg-ifa-card-muted px-4 py-3 text-sm"><option>Instructor</option><option>Admin</option></select></label>
    {#if role === 'Instructor'}
      <fieldset class="md:col-span-2"><legend class="text-xs font-semibold text-ifa-text-secondary">Assigned courses</legend><p class="mt-1 text-[11px] text-ifa-text-muted">Instructors can manage only selected courses. Admins manage the complete organization workspace.</p><div class="mt-2 grid max-h-44 gap-2 overflow-auto sm:grid-cols-2">{#each workspaceCourses as course}<label class="flex items-start gap-2 rounded-lg border border-ifa-border p-2 text-xs"><input type="checkbox" checked={selectedCourseIds.includes(course.courseId)} on:change={() => toggleCourse(course.courseId)} />{course.title}</label>{/each}</div></fieldset>
    {/if}
    <label class="text-xs font-semibold text-ifa-text-secondary md:col-span-2">Invitation message<textarea bind:value={customMessage} maxlength="1000" rows="4" placeholder="Explain the organization, their role, and what they will teach." class="mt-1 w-full rounded-xl border border-ifa-border bg-ifa-card-muted px-4 py-3 text-sm"></textarea></label>
    <button disabled={inviting || !email.trim() || (role === 'Instructor' && selectedCourseIds.length === 0)} class="inline-flex items-center justify-center gap-2 rounded-xl bg-ifa-pine px-4 py-3 text-sm font-bold text-white disabled:opacity-50 md:w-max"><UserPlus class="h-4 w-4" />{inviting ? 'Sending…' : 'Send invitation'}</button>
  </form>
  {#if shareUrl}<div class="mt-4 rounded-xl border border-ifa-border bg-ifa-card p-4"><p class="flex items-center gap-1 text-xs font-bold text-ifa-text-primary"><Link2 class="h-3.5 w-3.5" />Shareable invitation link</p><p class="mt-2 break-all text-xs text-ifa-text-secondary">{shareUrl}</p><button type="button" on:click={copyShareLink} class="mt-2 inline-flex items-center gap-1 text-xs font-bold text-ifa-pine"><Copy class="h-3.5 w-3.5" />Copy link</button></div>{/if}
  {#if error}<p role="alert" class="mt-4 text-sm text-red-700">{error}</p>{/if}

  <section class="mt-8 overflow-hidden rounded-2xl border border-ifa-border bg-ifa-card">
    <h2 class="border-b border-ifa-border px-5 py-4 font-bold">Active members</h2>
    {#if !loading}
      {#each members as member}
        <div class="flex flex-wrap items-center justify-between gap-3 border-b border-ifa-border px-5 py-4 last:border-b-0">
          <div><p class="font-semibold">{member.name}</p><p class="text-xs text-ifa-text-muted">{member.email}</p></div>
          <div class="flex items-center gap-3"><StatusBadge label={member.role} tone={member.role === 'Owner' ? 'info' : 'neutral'} />{#if member.role !== 'Owner'}<button on:click={() => remove(member.id)} aria-label={`Remove ${member.name}`} class="rounded-lg p-2 text-red-700 hover:bg-red-50"><Trash2 class="h-4 w-4" /></button>{/if}</div>
        </div>
      {/each}
    {/if}
  </section>

  {#if pending.length > 0}
    <section class="mt-6 rounded-2xl border border-ifa-border bg-ifa-card p-5"><h2 class="font-bold">Pending invitations</h2>{#each pending as invitation}<div class="mt-3 flex justify-between text-sm"><span>{invitation.email}</span><span class="text-ifa-text-muted">{invitation.role}</span></div>{/each}</section>
  {/if}
  {/if}
</main>
