<script lang="ts">
  import { onMount } from 'svelte';
  import { ShieldCheck, Users, Globe2, Save, Loader2, RefreshCw } from 'lucide-svelte';
  import { apiErrorMessage, authApi, settingsApi, type LearnerSettingsDto } from '$lib/api';
  import { refreshSession, session } from '$lib/stores/sessionStore';
  import { managedPresenceKind } from '$lib/publicPresence';

  let name = '';
  let avatarUrl = '';
  let settings: LearnerSettingsDto | null = null;
  let accountLoaded = false;
  let preferencesLoaded = false;
  let loading = true;
  let saving = false;
  let error = '';
  let notice = '';
  $: workspace = $session.workspaces?.find((item) => item.id === $session.activeWorkspaceId);
  $: management = managedPresenceKind(workspace);

  onMount(load);

  async function load() {
    loading = true;
    error = '';
    const [accountResult, settingsResult] = await Promise.allSettled([authApi.me(), settingsApi.get()]);
    if (accountResult.status === 'fulfilled') {
      name = accountResult.value.name;
      avatarUrl = accountResult.value.avatarUrl ?? '';
      accountLoaded = true;
    } else {
      accountLoaded = false;
    }
    if (settingsResult.status === 'fulfilled') {
      settings = settingsResult.value;
      preferencesLoaded = true;
    } else {
      preferencesLoaded = false;
    }
    const unavailable = [!accountLoaded && 'account profile', !preferencesLoaded && 'Studio preferences'].filter(Boolean);
    if (unavailable.length) error = `${unavailable.join(' and ')} could not be loaded. Other settings remain available and will not overwrite missing data.`;
    loading = false;
  }

  async function save() {
    if (saving || (!accountLoaded && !preferencesLoaded)) return;
    saving = true;
    error = '';
    notice = '';
    try {
      const updates: Promise<unknown>[] = [];
      if (accountLoaded) updates.push(authApi.updateMe({ name: name.trim(), avatarUrl: avatarUrl.trim() || undefined }));
      if (preferencesLoaded && settings) updates.push(settingsApi.update({
        weeklyDigest: settings.weeklyDigest,
        assessmentResults: settings.assessmentResults,
        dailyReminders: settings.dailyReminders,
        theme: settings.theme,
        fontSize: settings.fontSize,
        compactMode: settings.compactMode,
        reducedMotion: settings.reducedMotion
      }));
      await Promise.all(updates);
      await refreshSession();
      notice = 'Studio settings saved.';
    } catch (cause) {
      error = apiErrorMessage(cause, 'Studio settings could not be saved.');
    } finally {
      saving = false;
    }
  }
</script>

<svelte:head><title>Studio settings · Witforge</title></svelte:head>

<main class="settings-shell">
  <header><p>Educator Studio</p><h1>Settings built for teaching.</h1><span>Manage your educator identity, workspace, notifications, accessibility, and sign-in security without entering the learner experience.</span></header>

  {#if error}<div class="feedback error" role="alert"><span>{error}</span><button type="button" on:click={load} disabled={loading}><RefreshCw />Retry</button></div>{/if}
  {#if notice}<p class="feedback notice" role="status">{notice}</p>{/if}

  {#if loading}
    <p class="loading"><Loader2 />Loading Studio settings…</p>
  {:else}
    <div class="settings-grid">
      <section>
        <h2>Educator identity</h2><p>The name and image shown across Studio and educator-owned content.</p>
        <label>Display name<input bind:value={name} maxlength="120" disabled={!accountLoaded} /></label>
        <label>Avatar URL<input type="url" bind:value={avatarUrl} maxlength="2000" disabled={!accountLoaded} placeholder="https://…" /></label>
      </section>

      <section>
        <h2>Active workspace</h2><p>Navigation and course creation are scoped to this workspace.</p>
        <div class="workspace-card"><strong>{workspace?.name ?? 'No active workspace'}</strong><span>{workspace?.type ?? 'Unavailable'} · {workspace?.role ?? 'No role'}</span></div>
        <div class="capability-links">
          {#if management === 'Organization'}<a href="/studio/team"><Users />Manage team and roles</a>{/if}
          {#if !management}<span class="text-xs text-ifa-text-muted">Workspace management requires a verified workspace and an owner or admin role.</span>
          {:else if $session.studioFeatures.publicPresence}<a href="/studio/site"><Globe2 />{management === 'Organization' ? 'Manage organization site' : 'Manage public educator profile'}</a>
          {:else}<span class="text-xs text-ifa-text-muted">Public presence is not enabled for this deployment.</span>{/if}
        </div>
      </section>

      {#if settings}
        <section>
          <h2>Studio notifications</h2><p>Keep operational updates useful without learner-only recommendation noise.</p>
          <label class="check"><input type="checkbox" bind:checked={settings.weeklyDigest} /><span><strong>Weekly Studio digest</strong><small>Course activity, enrollments, and pending authoring work.</small></span></label>
          <label class="check"><input type="checkbox" bind:checked={settings.assessmentResults} /><span><strong>Assessment and submission alerts</strong><small>Important learner work requiring educator attention.</small></span></label>
          <label class="check"><input type="checkbox" bind:checked={settings.dailyReminders} /><span><strong>Daily operational reminders</strong><small>Scheduled classes, reviews, and unfinished drafts.</small></span></label>
        </section>

        <section>
          <h2>Accessibility and display</h2><p>These preferences affect authenticated Studio screens, not public course designs.</p>
          <label>Application theme<select bind:value={settings.theme}><option value="system">System</option><option value="light">Light</option><option value="dark">Dark</option></select></label>
          <label>Interface text size<select bind:value={settings.fontSize}><option value="small">Compact</option><option value="medium">Standard</option><option value="large">Large</option></select></label>
          <label class="check"><input type="checkbox" bind:checked={settings.reducedMotion} /><span><strong>Reduce motion</strong><small>Minimize non-essential transitions and animation.</small></span></label>
          <label class="check"><input type="checkbox" bind:checked={settings.compactMode} /><span><strong>Compact data views</strong><small>Fit more courses and operational data on larger screens.</small></span></label>
        </section>
      {/if}

      <section class="security">
        <ShieldCheck /><div><h2>Sign-in security</h2><p>Manage password, MFA, recovery codes, and active sessions.</p><a href="/settings/security">Open security center</a></div>
      </section>
    </div>

    <button class="save" type="button" on:click={save} disabled={saving || (!accountLoaded && !preferencesLoaded)}>{#if saving}<Loader2 />{/if}<Save />{saving ? 'Saving…' : 'Save Studio settings'}</button>
  {/if}
</main>

<style>
  .settings-shell{width:min(100%,76rem);margin:0 auto;padding:clamp(1rem,3vw,3rem)}header{padding:2rem 0 2.5rem;border-bottom:1px solid var(--wf-border)}header p{color:#176b4a;font-size:.6rem;font-weight:900;letter-spacing:.15em;text-transform:uppercase}header h1{max-width:55rem;margin:.7rem 0;font-size:clamp(2.8rem,6vw,6.5rem);font-weight:430;line-height:.88;letter-spacing:-.055em}header span{display:block;max-width:48rem;color:var(--wf-text-muted);font-size:.75rem;line-height:1.7}.feedback{display:flex;align-items:center;justify-content:space-between;gap:1rem;margin-top:1rem;padding:.8rem 1rem;border:1px solid;font-size:.68rem}.feedback.error{border-color:#dba39e;background:#fff0ef;color:#8c1d18}.feedback.notice{border-color:#8ab69d;background:#edf8f1;color:#145c40}.feedback button{display:flex;align-items:center;gap:.3rem;font-weight:800}.feedback :global(svg),.loading :global(svg),.save :global(svg){width:.9rem}.loading{display:flex;justify-content:center;gap:.5rem;padding:6rem;color:var(--wf-text-muted)}.loading :global(svg){animation:spin 1s linear infinite}.settings-grid{display:grid;grid-template-columns:1fr 1fr;gap:1px;margin-top:1.5rem;border:1px solid var(--wf-border);background:var(--wf-border)}section{padding:1.5rem;background:var(--wf-surface-raised)}section h2{font-size:.85rem}section>p,.security p{margin:.35rem 0 1.2rem;color:var(--wf-text-muted);font-size:.62rem;line-height:1.55}section>label:not(.check){display:block;margin-top:1rem;font-size:.62rem;font-weight:800}input:not([type='checkbox']),select{width:100%;margin-top:.4rem;padding:.72rem;border:1px solid var(--wf-border);background:var(--wf-surface-canvas);font-size:.68rem}.check{display:flex;align-items:flex-start;gap:.65rem;margin-top:.9rem;padding:.8rem;border:1px solid var(--wf-border)}.check input{margin-top:.15rem}.check strong,.check small{display:block}.check strong{font-size:.64rem}.check small{margin-top:.2rem;color:var(--wf-text-muted);font-size:.56rem;line-height:1.45}.workspace-card{padding:1rem;background:var(--wf-surface-muted)}.workspace-card strong,.workspace-card span{display:block}.workspace-card strong{font-size:.78rem}.workspace-card span{margin-top:.25rem;color:var(--wf-text-muted);font-size:.58rem}.capability-links{display:flex;flex-wrap:wrap;gap:.5rem;margin-top:.8rem}.capability-links a{display:flex;align-items:center;gap:.35rem;padding:.6rem;border:1px solid var(--wf-border);font-size:.58rem;font-weight:800}.capability-links :global(svg){width:.8rem}.security{display:flex;align-items:flex-start;gap:1rem}.security>:global(svg){width:1.4rem;color:#176b4a}.security div{flex:1}.security a{font-size:.62rem;font-weight:850;text-decoration:underline}.save{display:flex;align-items:center;gap:.4rem;margin-top:1.2rem;padding:.85rem 1.2rem;border-radius:999px;color:#17221c;background:#c7f464;font-size:.68rem;font-weight:850}.save:disabled{opacity:.5}@keyframes spin{to{transform:rotate(360deg)}}@media(max-width:760px){.settings-grid{grid-template-columns:1fr}header h1{font-size:3.5rem}}
</style>
