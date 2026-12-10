<script setup lang="ts">
import { Layers, Gamepad2, Activity } from '@lucide/vue'
import type { GameDefinition } from '../types'

defineProps<{ current: string; games: GameDefinition[]; selected: string | null }>()

const emit = defineEmits<{ (event: 'navigate', view: string): void; (event: 'select', key: string): void }>()

const items = [
  { id: 'mods', label: 'mod 库', icon: Layers },
  { id: 'games', label: '游戏', icon: Gamepad2 },
  { id: 'status', label: '部署状态', icon: Activity },
]
</script>

<template>
  <aside class="flex w-56 shrink-0 flex-col border-r border-border bg-card/40">
    <div class="flex items-center gap-2 px-4 py-4">
      <div class="flex size-8 items-center justify-center rounded-md bg-primary text-sm font-bold text-primary-foreground">
        RR
      </div>
      <div class="leading-tight">
        <div class="text-sm font-semibold">RRModManager</div>
        <div class="text-xs text-muted-foreground">RE Engine mod 管理</div>
      </div>
    </div>

    <nav class="flex flex-col gap-1 px-2">
      <button
        v-for="item in items"
        :key="item.id"
        class="flex items-center gap-2 rounded-md px-3 py-2 text-sm transition-colors"
        :class="current === item.id ? 'bg-accent text-accent-foreground' : 'text-muted-foreground hover:bg-accent/60'"
        @click="emit('navigate', item.id)"
      >
        <component :is="item.icon" class="size-4" />
        {{ item.label }}
      </button>
    </nav>

    <div class="mt-auto border-t border-border p-3">
      <label class="mb-1 block text-xs text-muted-foreground">当前游戏</label>
      <select
        class="w-full rounded-md border border-border bg-background px-2 py-1.5 text-sm"
        :value="selected ?? ''"
        @change="emit('select', ($event.target as HTMLSelectElement).value)"
      >
        <option v-if="games.length === 0" value="">（未注册）</option>
        <option v-for="game in games" :key="game.key" :value="game.key">
          {{ game.displayName }}
        </option>
      </select>
    </div>
  </aside>
</template>
