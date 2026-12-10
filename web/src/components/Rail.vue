<script setup lang="ts">
import { House, Plus } from '@lucide/vue'
import type { GameDefinition } from '../types'

defineProps<{ games: GameDefinition[]; context: string }>()
const emit = defineEmits<{ (event: 'select', value: string): void }>()

/** 游戏图标先用首字母 + 稳定色相，等有封面资源再换图。 */
function hue(key: string) {
  let hash = 0
  for (const char of key) {
    hash = (hash * 31 + char.charCodeAt(0)) % 360
  }
  return hash
}
</script>

<template>
  <nav class="flex w-[72px] shrink-0 flex-col items-center gap-1 border-r border-border/70 bg-card/30 py-3">
    <button
      class="flex size-11 items-center justify-center rounded-lg transition-colors"
      :class="context === 'home' ? 'bg-accent text-accent-foreground' : 'text-muted-foreground hover:bg-accent/50'"
      title="Home"
      @click="emit('select', 'home')"
    >
      <House class="size-5" />
    </button>

    <div class="my-1 h-px w-8 bg-border" />

    <button
      v-for="game in games"
      :key="game.key"
      class="group relative flex size-11 items-center justify-center rounded-lg text-sm font-semibold transition-colors"
      :class="context === game.key ? 'bg-accent text-accent-foreground' : 'text-muted-foreground hover:bg-accent/50'"
      :title="game.displayName"
      @click="emit('select', game.key)"
    >
      <span
        class="flex size-8 items-center justify-center rounded-md text-xs"
        :style="{ backgroundColor: `oklch(0.55 0.12 ${hue(game.key)})` }"
        :class="context === game.key ? 'text-white' : 'text-white/85'"
      >
        {{ game.displayName.slice(0, 1).toUpperCase() }}
      </span>
      <span
        v-if="context === game.key"
        class="absolute -left-[13px] h-6 w-[3px] rounded-r bg-primary"
      />
    </button>

    <button
      class="mt-1 flex size-11 items-center justify-center rounded-lg text-muted-foreground/50"
      title="添加游戏（P2 支持）"
      disabled
    >
      <Plus class="size-5" />
    </button>
  </nav>
</template>
