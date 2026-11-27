<script lang="ts">
  import { profileAccent, workLinks } from '$lib/publicPresence';

  export let data: { profile: {
    displayName: string; headline: string; bio: string; links: unknown; expertise: string[];
    theme?: Record<string, unknown>;
    courses: Array<{ id: string; title: string; description: string; category: string; coverImageUrl?: string | null }>;
  } };
  $: profile = data.profile;
  $: theme = profile.theme ?? {};
  $: layout = String(theme.layout ?? 'Editorial').toLowerCase();
  $: links = workLinks(profile.links);
</script>

<svelte:head><title>{profile.displayName} · Witforge Educator</title><meta name="description" content={profile.headline || profile.bio} /></svelte:head>

<main class="public-profile" data-layout={layout} style:--profile-accent={profileAccent(theme.accent)}>
  <nav aria-label="Profile navigation"><a href="/">Witforge</a><div class="profile-anchors">{#if links.length}<a href="#work">Selected work</a>{/if}{#if theme.showCourses !== false}<a href="#courses">Courses</a>{/if}</div></nav>
  <header class:text-center={theme.heroAlignment === 'Center'}>
    <p>Verified Witforge educator</p><h1>{profile.displayName}</h1>{#if profile.headline}<h2>{profile.headline}</h2>{/if}<div class="bio">{profile.bio}</div>
    {#if links.length}<section id="work" aria-labelledby="work-title"><h2 id="work-title">Selected work</h2><div class="links">{#each links as link}<a href={link.url} target="_blank" rel="noopener noreferrer">{link.label}</a>{/each}</div></section>{/if}
  </header>
  {#if theme.showExpertise !== false && Array.isArray(profile.expertise) && profile.expertise.length}<section class="expertise"><p>Areas of expertise</p><div>{#each profile.expertise as item}<span>{item}</span>{/each}</div></section>{/if}
  {#if theme.showCourses !== false}<section id="courses" class="courses"><div><p>Published learning</p><h2>Courses by {profile.displayName}</h2></div>{#if profile.courses?.length}<div class="course-grid">{#each profile.courses as course}<article>{#if course.coverImageUrl}<img src={course.coverImageUrl} alt="" />{/if}<div><span>{course.category}</span><h3>{course.title}</h3><p>{course.description}</p><a href={`/courses/${course.id}`}>View course</a></div></article>{/each}</div>{:else}<p class="empty">Published courses will appear here.</p>{/if}</section>{/if}
  <footer>Educator profile hosted by Witforge</footer>
</main>

<style>
  .public-profile{overflow-wrap:anywhere}.profile-anchors{display:flex;gap:1rem}#work{margin-top:2rem}#work-title{font-family:inherit;font-weight:750;font-size:1rem}#work .links{margin-top:.65rem}
  .public-profile{min-height:100vh;color:#222820;background:#f5f1e8;font-family:Manrope,system-ui,sans-serif}.public-profile nav{display:flex;justify-content:space-between;padding:1.2rem clamp(1rem,5vw,5rem);border-bottom:1px solid rgba(34,40,32,.18)}nav a{font-size:.72rem;font-weight:850}header{padding:clamp(4rem,10vw,9rem) clamp(1rem,8vw,9rem);border-bottom:1px solid rgba(34,40,32,.16)}header>p,.courses>div>p,.expertise>p{color:var(--profile-accent);font-size:.6rem;font-weight:900;letter-spacing:.15em;text-transform:uppercase}header h1{max-width:70rem;margin:1rem 0;font-family:'Newsreader Variable';font-size:clamp(4rem,10vw,10rem);font-weight:430;line-height:.8;letter-spacing:-.06em}header h2{max-width:55rem;font-size:clamp(1.2rem,2.5vw,2rem);font-weight:550}header .bio{max-width:52rem;margin-top:1.5rem;white-space:pre-line;font-size:.82rem;line-height:1.8}.text-center h1,.text-center h2,.text-center .bio{margin-inline:auto}.links{display:flex;flex-wrap:wrap;gap:.5rem;margin-top:1.5rem}.text-center .links{justify-content:center}.links a,.course-grid a{padding:.65rem .9rem;color:white;background:var(--profile-accent);font-size:.65rem;font-weight:850}.expertise{display:grid;grid-template-columns:12rem 1fr;gap:2rem;padding:2rem clamp(1rem,8vw,9rem);border-bottom:1px solid rgba(34,40,32,.16)}.expertise>div{display:flex;flex-wrap:wrap;gap:.5rem}.expertise span{padding:.55rem .75rem;border:1px solid rgba(34,40,32,.25);font-size:.64rem;font-weight:750}.courses{padding:clamp(3rem,7vw,7rem) clamp(1rem,8vw,9rem)}.courses h2{margin-top:.7rem;font-family:'Newsreader Variable';font-size:clamp(2.8rem,6vw,6rem);font-weight:430;line-height:.9}.course-grid{display:grid;grid-template-columns:repeat(3,1fr);gap:1px;margin-top:3rem;background:rgba(34,40,32,.2)}article{background:#fffdf8}article img{width:100%;aspect-ratio:16/9;object-fit:cover}article>div{padding:1.3rem}article span{color:var(--profile-accent);font-size:.55rem;font-weight:900;text-transform:uppercase}article h3{margin-top:.7rem;font-family:'Newsreader Variable';font-size:1.8rem;line-height:1}article p{margin:1rem 0;color:#596057;font-size:.66rem;line-height:1.6}.empty{margin-top:2rem;color:#596057}.public-profile[data-layout='minimal'] header h1{font-family:Manrope,system-ui,sans-serif;font-size:clamp(3rem,7vw,7rem);font-weight:750}.public-profile[data-layout='bold'] header{color:#f5f1e8;background:var(--profile-accent)}.public-profile[data-layout='bold'] header>p{color:#c7f464}footer{padding:2rem;text-align:center;border-top:1px solid rgba(34,40,32,.16);font-size:.58rem}@media(max-width:800px){.expertise{grid-template-columns:1fr}.course-grid{grid-template-columns:1fr 1fr}}@media(max-width:560px){header{padding-block:4rem}.course-grid{grid-template-columns:1fr}}
</style>
