<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { Minus, Square, Copy, X } from '@lucide/vue'
import { windowApi } from '../rpc'

defineProps<{ title: string; subtitle?: string; version?: string }>()

const maximized = ref(false)

onMounted(async () => {
  try {
    maximized.value = (await windowApi.state()).maximized
  } catch {
    // 浏览器 Mock 或宿主未实现时忽略，按钮仍可点。
  }
})

async function toggleMaximize() {
  const state = await windowApi.toggleMaximize()
  maximized.value = state.maximized
}

function onMouseDown(event: MouseEvent) {
  if ((event.target as HTMLElement).closest('[data-no-drag]')) {
    return
  }

  // 双击标题栏等于最大化/还原，和系统标题栏行为一致。
  if (event.detail === 2) {
    void toggleMaximize()
    return
  }

  void windowApi.drag()
}
</script>

<template>
  <header
    data-rrm-titlebar
    class="flex h-10 shrink-0 select-none items-center border-b border-border/70 bg-card/60 pl-3"
    @mousedown="onMouseDown"
  >
    <div class="flex min-w-0 items-center gap-2">
      <div class="flex size-5 items-center justify-center rounded bg-primary text-[10px] font-bold text-primary-foreground">
        RR
      </div>
      <span class="truncate text-sm font-medium">{{ title }}</span>
      <span v-if="subtitle" class="truncate text-xs text-muted-foreground">{{ subtitle }}</span>
    </div>

    <div class="ml-auto flex items-center gap-1">
      <span v-if="version" class="mr-1 text-[11px] text-muted-foreground">{{ version }}</span>

      <button
        data-no-drag
        class="flex size-8 items-center justify-center rounded text-muted-foreground hover:bg-accent hover:text-foreground"
        title="最小化"
        @click="windowApi.minimize()"
      >
        <Minus class="size-4" />
      </button>
      <button
        data-no-drag
        class="flex size-8 items-center justify-center rounded text-muted-foreground hover:bg-accent hover:text-foreground"
        :title="maximized ? '还原' : '最大化'"
        @click="toggleMaximize"
      >
        <component :is="maximized ? Copy : Square" class="size-3.5" />
      </button>
      <button
        data-no-drag
        class="flex size-10 items-center justify-center rounded text-muted-foreground hover:bg-destructive hover:text-white"
        title="关闭"
        @click="windowApi.close()"
      >
        <X class="size-4" />
      </button>
    </div>
  </header>
</template>
