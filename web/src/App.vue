<script setup lang="ts">
import { onMounted, ref } from 'vue'
import Sidebar from './components/Sidebar.vue'
import GamesView from './views/GamesView.vue'
import ModsView from './views/ModsView.vue'
import StatusView from './views/StatusView.vue'
import { rpc } from './rpc'
import type { AppInfo, GameDefinition } from './types'

const view = ref<'mods' | 'games' | 'status'>('mods')
const games = ref<GameDefinition[]>([])
const selected = ref<string | null>(null)
const info = ref<AppInfo | null>(null)
const error = ref<string | null>(null)

onMounted(async () => {
  try {
    info.value = await rpc.call<AppInfo>('app.info')
    games.value = await rpc.call<GameDefinition[]>('games.list')
    selected.value = games.value[0]?.key ?? null
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    // 宿主 --self-test 依赖这两个标记判断桥是否通、首屏是否加载完。
    window.__rrmError = error.value
    window.__rrmReady = true
  }
})

function navigate(next: string) {
  view.value = next as typeof view.value
}
</script>

<template>
  <div class="flex h-full">
    <Sidebar :current="view" :games="games" :selected="selected" @navigate="navigate" @select="selected = $event" />

    <main class="flex min-w-0 flex-1 flex-col">
      <div v-if="error" class="border-b border-destructive/40 bg-destructive/10 px-6 py-2 text-xs text-destructive">
        连接宿主失败：{{ error }}
      </div>

      <ModsView v-if="view === 'mods'" :game-key="selected" />
      <GamesView v-else-if="view === 'games'" />
      <StatusView v-else :game-key="selected" />
    </main>

    <footer class="sr-only">{{ info?.version }}</footer>
  </div>
</template>
