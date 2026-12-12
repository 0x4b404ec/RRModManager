<script setup lang="ts">
import { computed, ref } from 'vue'
import { Plus, Loader2, Settings, RotateCcw, Sun, Moon } from '@lucide/vue'
import type { GameDefinition, PresetInfo, ThemeMode } from '../types'

const props = defineProps<{
  games: GameDefinition[]
  presets: PresetInfo[]
  icons: Record<string, string>
  downloadActive: boolean
  downloadCount: number
  downloadPercent: number | null
  version: string | null
  context: string
  themeMode: ThemeMode
  dark: boolean
  railOrder: string[]
}>()

const emit = defineEmits<{
  (event: 'select', value: string): void
  (event: 'registerPreset', presetId: string): void
  (event: 'openDownloads'): void
  (event: 'openSettings'): void
  (event: 'toggleTheme'): void
  (event: 'resetTheme'): void
  (event: 'reorderRail', order: string[]): void
}>()

/** 预置但还没指定目录的游戏：出现在左栏，点了先选目录。 */
const pinnedPresets = computed(() => props.presets.filter((preset) => preset.pinned && !preset.registered))

interface RailItem {
  id: string
  kind: 'game' | 'preset'
  key: string
  title: string
  initial: string
  icon?: string
  active: boolean
}

const railItems = computed<RailItem[]>(() => {
  const items: RailItem[] = [
    ...props.games.filter((game) => !game.hiddenInRail).map((game) => ({
      id: `game:${game.key}`,
      kind: 'game' as const,
      key: game.key,
      title: game.displayName,
      initial: game.displayName.slice(0, 1).toUpperCase(),
      icon: props.icons[game.key],
      active: props.context === game.key,
    })),
    ...pinnedPresets.value.map((preset) => ({
      id: `preset:${preset.id}`,
      kind: 'preset' as const,
      key: preset.id,
      title: `添加 ${preset.displayName}（点击选择游戏目录）`,
      initial: preset.displayName.slice(0, 1).toUpperCase(),
      active: false,
    })),
  ]

  const order = new Map(props.railOrder.map((id, index) => [id, index]))
  return items.sort((a, b) => {
    const ai = order.get(a.id) ?? Number.MAX_SAFE_INTEGER
    const bi = order.get(b.id) ?? Number.MAX_SAFE_INTEGER
    return ai - bi || a.title.localeCompare(b.title)
  })
})

const draggingId = ref<string | null>(null)
const dragOverId = ref<string | null>(null)

function startDrag(event: DragEvent, item: RailItem) {
  draggingId.value = item.id
  if (event.dataTransfer) {
    event.dataTransfer.effectAllowed = 'move'
    event.dataTransfer.setData('text/plain', item.id)
  }
}

function dropOn(event: DragEvent, target: RailItem) {
  event.preventDefault()
  const source = draggingId.value ?? event.dataTransfer?.getData('text/plain') ?? null
  draggingId.value = null
  dragOverId.value = null
  if (!source || source === target.id) {
    return
  }

  const ids = railItems.value.map((item) => item.id)
  const from = ids.indexOf(source)
  const to = ids.indexOf(target.id)
  if (from < 0 || to < 0) {
    return
  }

  ids.splice(to, 0, ids.splice(from, 1)[0])
  emit('reorderRail', ids)
}

function endDrag() {
  draggingId.value = null
  dragOverId.value = null
}

function leaveDrag(item: RailItem) {
  if (dragOverId.value === item.id) {
    dragOverId.value = null
  }
}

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
  <nav class="flex w-[72px] shrink-0 flex-col items-center gap-1 border-r border-border/70 bg-sidebar py-3">
    <button
      class="flex size-11 items-center justify-center rounded-lg transition-colors"
      :class="context === 'home' ? 'bg-accent text-accent-foreground' : 'text-muted-foreground hover:bg-accent/50'"
      title="Home"
      @click="emit('select', 'home')"
    >
      <img src="/rrmark.png" alt="RRModManager" class="size-7 rounded-md" />
    </button>

    <div class="my-1 h-px w-8 bg-border" />

    <button
      v-for="item in railItems"
      :key="item.id"
      class="group relative flex size-11 cursor-grab items-center justify-center rounded-lg text-sm font-semibold transition-colors active:cursor-grabbing"
      :class="[
        item.active ? 'bg-accent text-accent-foreground' : 'text-muted-foreground hover:bg-accent/50',
        item.kind === 'preset' ? 'text-muted-foreground/70 hover:text-muted-foreground' : '',
        draggingId === item.id ? 'opacity-40' : '',
        dragOverId === item.id && draggingId !== item.id ? 'ring-2 ring-primary/70' : '',
      ]"
      :title="item.title"
      draggable="true"
      @click="item.kind === 'game' ? emit('select', item.key) : emit('registerPreset', item.key)"
      @dragstart="startDrag($event, item)"
      @dragover.prevent="dragOverId = item.id"
      @dragenter.prevent="dragOverId = item.id"
      @dragleave="leaveDrag(item)"
      @drop="dropOn($event, item)"
      @dragend="endDrag"
    >
      <img
        v-if="item.kind === 'game' && item.icon"
        data-rrm-game-icon
        :src="item.icon"
        :alt="item.title"
        class="size-8 rounded-md object-contain"
      />
      <span
        v-else-if="item.kind === 'game'"
        class="flex size-8 items-center justify-center rounded-md text-xs"
        :style="{ backgroundColor: `oklch(0.55 0.12 ${hue(item.key)})` }"
        :class="item.active ? 'text-white' : 'text-white/85'"
      >
        {{ item.initial }}
      </span>
      <span
        v-else
        class="flex size-8 items-center justify-center rounded-md border border-dashed border-border text-xs text-foreground/70"
        :style="{ backgroundColor: `oklch(0.45 0.07 ${hue(item.key)})` }"
      >
        {{ item.initial }}
      </span>
      <span
        v-if="item.active"
        class="absolute -left-[13px] h-6 w-[3px] rounded-r bg-primary"
      />
      <span
        v-if="item.kind === 'preset'"
        class="absolute bottom-0.5 right-0.5 flex size-4 items-center justify-center rounded-full bg-primary text-primary-foreground"
      >
        <Plus class="size-2.5" />
      </span>
    </button>

    <!-- 底部：下载 / 设置 / 版本号 -->
    <div class="mt-auto flex w-full flex-col items-center px-1.5 pb-1">
      <button
        v-if="downloadActive"
        data-rrm-download-icon
        class="relative mb-1 flex size-9 items-center justify-center rounded-lg bg-primary/15 text-primary transition-colors hover:bg-primary/25"
        :title="`下载中 ${downloadCount} 项（点击打开下载中心）`"
        @click="emit('openDownloads')"
      >
        <Loader2 class="size-5 animate-spin" />
        <span
          v-if="downloadCount > 1"
          class="absolute -right-1 -top-1 flex size-4 items-center justify-center rounded-full bg-primary text-[9px] text-primary-foreground"
        >
          {{ downloadCount }}
        </span>
      </button>

      <div v-if="downloadActive && downloadPercent !== null" class="mb-1 text-center text-[11px] text-primary">
        {{ downloadPercent }}%
      </div>

      <button
        class="mb-1 flex size-9 items-center justify-center rounded-lg text-muted-foreground transition-colors hover:bg-accent hover:text-foreground"
        :title="`主题：${themeMode === 'system' ? '跟随系统' : themeMode === 'light' ? '浅色' : '深色'}；左键切换明暗，右键恢复跟随系统`"
        @click="emit('toggleTheme')"
        @contextmenu.prevent="emit('resetTheme')"
      >
        <Moon v-if="dark" class="size-5" />
        <Sun v-else class="size-5" />
      </button>

      <button
        class="mb-1 flex size-9 items-center justify-center rounded-lg text-muted-foreground transition-colors hover:bg-accent hover:text-foreground"
        title="设置"
        @click="emit('openSettings')"
      >
        <Settings class="size-5" />
      </button>

      <div data-rrm-rail-version class="text-center text-[11px] text-muted-foreground/70">{{ version ? `v${version}` : '' }}</div>
    </div>
  </nav>
</template>
