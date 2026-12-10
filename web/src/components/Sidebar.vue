<script setup lang="ts">
import { computed } from 'vue'
import { LayoutDashboard, Gamepad2, Settings, Layers, Activity, FolderOpen, Download } from '@lucide/vue'
import type { GameDefinition } from '../types'

const props = defineProps<{ context: string; page: string; games: GameDefinition[]; downloadCount: number }>()
const emit = defineEmits<{ (event: 'navigate', page: string): void }>()

const homeItems = [
  { id: 'overview', label: '概览', icon: LayoutDashboard },
  { id: 'games', label: '游戏', icon: Gamepad2 },
  { id: 'downloads', label: '下载中心', icon: Download },
]

const gameItems = [
  { id: 'mods', label: 'mod 库', icon: Layers },
  { id: 'status', label: '部署状态', icon: Activity },
]

const game = computed(() => props.games.find((item) => item.key === props.context) ?? null)
const items = computed(() => (props.context === 'home' ? homeItems : gameItems))
</script>

<template>
  <aside class="flex w-56 shrink-0 flex-col border-r border-border/70 bg-card/20">
    <div class="px-4 pb-2 pt-4">
      <div class="truncate text-sm font-semibold">{{ context === 'home' ? 'Home' : game?.displayName ?? '游戏' }}</div>
      <div class="mt-0.5 truncate text-[11px] text-muted-foreground">
        {{ context === 'home' ? 'RRModManager 控制台' : `${game?.mode ?? ''} · ${game?.managedPaths.length ?? 0} 个受管路径` }}
      </div>
    </div>

    <nav class="flex flex-col gap-0.5 px-2 py-2">
      <button
        v-for="item in items"
        :key="item.id"
        class="flex items-center gap-2.5 rounded-md px-3 py-2 text-sm transition-colors"
        :class="page === item.id ? 'bg-accent text-accent-foreground' : 'text-muted-foreground hover:bg-accent/50'"
        @click="emit('navigate', item.id)"
      >
        <component :is="item.icon" class="size-4" />
        {{ item.label }}
        <span
          v-if="item.id === 'downloads' && downloadCount > 0"
          class="ml-auto rounded-full bg-primary px-1.5 py-0.5 text-[10px] text-primary-foreground"
        >
          {{ downloadCount }}
        </span>
      </button>
    </nav>

    <div v-if="game" class="mt-auto border-t border-border/70 px-3 py-3">
      <div class="mb-1 flex items-center gap-1.5 text-[11px] text-muted-foreground">
        <FolderOpen class="size-3.5" />
        <span class="truncate">游戏目录</span>
      </div>
      <p class="truncate font-mono text-[11px] leading-relaxed text-muted-foreground/80" :title="game.gameDirectory">
        {{ game.gameDirectory }}
      </p>
    </div>

    <!-- 设置固定在侧栏最下 -->
    <div class="border-t border-border/70 p-2" :class="game ? '' : 'mt-auto'">
      <button
        class="flex w-full items-center gap-2.5 rounded-md px-3 py-2 text-sm transition-colors"
        :class="page === 'settings' ? 'bg-accent text-accent-foreground' : 'text-muted-foreground hover:bg-accent/50'"
        @click="emit('navigate', 'settings')"
      >
        <Settings class="size-4" />
        设置
      </button>
    </div>
  </aside>
</template>
