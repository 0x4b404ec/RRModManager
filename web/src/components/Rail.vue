<script setup lang="ts">
import { computed } from 'vue'
import { House, Plus } from '@lucide/vue'
import type { GameDefinition, PresetInfo } from '../types'

const props = defineProps<{
  games: GameDefinition[]
  presets: PresetInfo[]
  icons: Record<string, string>
  context: string
}>()
const emit = defineEmits<{
  (event: 'select', value: string): void
  (event: 'registerPreset', presetId: string): void
}>()

/** 预置但还没指定目录的游戏：出现在左栏，点了先选目录。 */
const pinnedPresets = computed(() => props.presets.filter((preset) => preset.pinned && !preset.registered))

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
      <img
        v-if="icons[game.key]"
        data-rrm-game-icon
        :src="icons[game.key]"
        :alt="game.displayName"
        class="size-8 rounded-md object-contain"
      />
      <span
        v-else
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

    <!-- 预置游戏：还没选目录，点了先让你选 -->
    <button
      v-for="preset in pinnedPresets"
      :key="preset.id"
      class="relative flex size-11 items-center justify-center rounded-lg text-sm font-semibold text-muted-foreground/70 transition-colors hover:bg-accent/40 hover:text-muted-foreground"
      :title="`添加 ${preset.displayName}（点击选择游戏目录）`"
      @click="emit('registerPreset', preset.id)"
    >
      <span
        class="flex size-8 items-center justify-center rounded-md border border-dashed border-border text-xs text-foreground/70"
        :style="{ backgroundColor: `oklch(0.45 0.07 ${hue(preset.id)})` }"
      >
        {{ preset.displayName.slice(0, 1).toUpperCase() }}
      </span>
      <span class="absolute bottom-0.5 right-0.5 flex size-4 items-center justify-center rounded-full bg-primary text-primary-foreground">
        <Plus class="size-2.5" />
      </span>
    </button>

    <button
      class="mt-1 flex size-11 items-center justify-center rounded-lg text-muted-foreground/50"
      title="添加其它游戏（用命令行 --preset）"
      disabled
    >
      <Plus class="size-5" />
    </button>
  </nav>
</template>
