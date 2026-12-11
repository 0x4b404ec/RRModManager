<script setup lang="ts">
import { computed } from 'vue'

/** shadcn-vue Progress 风格：圆角轨道 + 圆角指示条，值 0-100。 */
const props = defineProps<{
  value?: number | null
  class?: string | null
}>()

const percent = computed(() => Math.max(0, Math.min(100, props.value ?? 0)))
</script>

<template>
  <div
    class="relative h-2 w-full overflow-hidden rounded-full bg-primary/20"
    :class="props.class"
  >
    <div
      class="h-full w-full flex-1 rounded-full bg-primary transition-transform duration-300"
      :style="{ transform: `translateX(-${100 - percent}%)` }"
    />
  </div>
</template>
