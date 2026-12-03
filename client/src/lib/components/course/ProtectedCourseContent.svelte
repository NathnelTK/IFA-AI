<script lang="ts">
  export let enabled = false;

  function limitCopy(event: ClipboardEvent) {
    const region = event.currentTarget as HTMLElement;
    if (!(event.target instanceof Element) || event.target.closest('input, textarea, select, [contenteditable], [role="textbox"]')) return;
    const selection = region.ownerDocument.getSelection();
    if (selection && !selection.isCollapsed && region.contains(selection.anchorNode) && region.contains(selection.focusNode)) {
      event.preventDefault();
    }
  }
</script>

{#if enabled === true}
  <div>
    <p class="my-3 border-l-2 border-ifa-pine pl-3 text-xs text-ifa-text-secondary">
      <strong>Course use only.</strong>
      <span class="screen-notice">Please do not redistribute this material. Copy and print are limited here, but screenshots are still possible.</span>
      <span class="print-notice">This material is omitted from print at the educator's request.</span>
    </p>
    <div class="protected-body" on:copy={limitCopy}><slot /></div>
  </div>
{:else}
  <slot />
{/if}

<style>
  .print-notice { display: none; }
  @media print {
    .protected-body, .screen-notice { display: none !important; }
    .print-notice { display: inline; }
  }
</style>
