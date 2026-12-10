<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { Minus, Square, Copy, X } from '@lucide/vue'
import { windowApi } from '../rpc'

/**
 * 没有标题栏，所以窗口按钮浮在右上角。
 * 位置刻意贴边，避免挡住内容区的操作按钮（那些在 40px 以下）。
 */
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
</script>

<template>
  <div
    data-rrm-window-controls
    class="absolute right-2 top-1.5 z-50 flex select-none items-center gap-0.5 rounded-lg border border-border/40 bg-card/70 p-0.5 backdrop-blur"
  >
    <button
      class="flex size-7 items-center justify-center rounded-md text-muted-foreground transition-colors hover:bg-accent hover:text-foreground"
      title="最小化"
      @click="windowApi.minimize()"
    >
      <Minus class="size-3.5" />
    </button>
    <button
      class="flex size-7 items-center justify-center rounded-md text-muted-foreground transition-colors hover:bg-accent hover:text-foreground"
      :title="maximized ? '还原' : '最大化'"
      @click="toggleMaximize"
    >
      <component :is="maximized ? Copy : Square" class="size-3" />
    </button>
    <button
      class="flex size-7 items-center justify-center rounded-md text-muted-foreground transition-colors hover:bg-destructive hover:text-white"
      title="关闭"
      @click="windowApi.close()"
    >
      <X class="size-3.5" />
    </button>
  </div>
</template>
