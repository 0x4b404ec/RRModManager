<script setup lang="ts">
import { LayoutDashboard, Gamepad2, Download } from '@lucide/vue'

defineProps<{ page: string; downloadCount: number }>()
const emit = defineEmits<{ (event: 'navigate', page: string): void }>()

const homeItems = [
  { id: 'overview', label: '概览', icon: LayoutDashboard },
  { id: 'games', label: '游戏', icon: Gamepad2 },
  { id: 'downloads', label: '下载中心', icon: Download },
]
</script>

<template>
  <aside class="flex w-48 shrink-0 flex-col border-r border-border/70 bg-sidebar">
    <div class="px-4 pb-2 pt-4">
      <div class="truncate text-sm font-semibold">Home</div>
      <div class="mt-0.5 truncate text-[11px] text-muted-foreground">RRModManager 控制台</div>
    </div>

    <nav class="flex flex-col gap-0.5 px-2 py-2">
      <button
        v-for="item in homeItems"
        :key="item.id"
        class="flex items-center gap-2.5 rounded-md px-3 py-2 text-sm transition-colors"
        :class="page === item.id ? 'bg-accent text-accent-foreground' : 'text-muted-foreground hover:bg-accent/50'"
        @click="emit('navigate', item.id)"
      >
        <component :is="item.icon" class="size-4" />
        {{ item.label }}
        <span
          v-if="item.id === 'downloads' && downloadCount > 0"
          class="ml-auto rounded-full bg-primary px-1.5 py-0.5 text-[11px] text-primary-foreground"
        >
          {{ downloadCount }}
        </span>
      </button>
    </nav>
  </aside>
</template>
