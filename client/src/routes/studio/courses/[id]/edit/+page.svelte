<script lang="ts">
  import { page } from '$app/stores';
  import StudioDraftEditor from '$lib/components/studio/StudioDraftEditor.svelte';
</script>

{#key $page.params.id}
  <StudioDraftEditor id={$page.params.id ?? ''} />
{/key}
