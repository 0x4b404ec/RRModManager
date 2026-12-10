<script setup lang="ts">
import { onMounted, ref, watch } from 'vue'
import WindowControls from './components/WindowControls.vue'
import Rail from './components/Rail.vue'
import Sidebar from './components/Sidebar.vue'
import HomeView from './views/HomeView.vue'
import GamesView from './views/GamesView.vue'
import ModsView from './views/ModsView.vue'
import StatusView from './views/StatusView.vue'
import SettingsView from './views/SettingsView.vue'
import { rpc, windowApi } from './rpc'
import type { AppInfo, GameDefinition, PresetInfo } from './types'

const context = ref('home')
const page = ref('overview')
const games = ref<GameDefinition[]>([])
const presets = ref<PresetInfo[]>([])
const icons = ref<Record<string, string>>({})
const download = ref<{ label: string; received: number; total: number | null } | null>(null)
const info = ref<AppInfo | null>(null)
const error = ref<string | null>(null)

onMounted(async () => {
  rpc.onNotification((notification) => {
    if (notification.method === 'download.progress') {
      download.value = {
        label: String(notification.params.label ?? '下载'),
        received: Number(notification.params.received ?? 0),
        total: notification.params.total == null ? null : Number(notification.params.total),
      }
    } else if (notification.method === 'download.done') {
      download.value = null
    }
  })

  try {
    info.value = await rpc.call<AppInfo>('app.info')
    await reloadGames()
    // 窗口控制是宿主能力：这里顺带验证宿主注册了 window.*，缺了就是装配错误。
    await windowApi.state()
    applyHash()
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    // 宿主 --self-test 依赖这两个标记：桥是否通、首屏是否加载完。
    window.__rrmError = error.value
    window.__rrmReady = true
  }
})

async function reloadGames() {
  games.value = await rpc.call<GameDefinition[]>('games.list')
  presets.value = await rpc.call<PresetInfo[]>('games.presets')
  icons.value = await rpc.call<Record<string, string>>('games.icons')
}

/** 点左栏预置游戏：选目录后按预设注册，然后直接切过去。 */
async function registerPreset(presetId: string) {
  try {
    const directory = await rpc.call<string | null>('file.pickFolder')
    if (!directory) {
      return
    }

    const game = await rpc.call<GameDefinition>('games.register', { presetId, directory })
    await reloadGames()
    selectContext(game.key)
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
  }
}

/** 深链接：宿主可用 --route /game/re4/mods 直接打开某个游戏页（也方便自动化截图）。 */
function applyHash() {
  const parts = location.hash.replace(/^#\/?/, '').split('/').filter(Boolean)

  if (parts[0] === 'game' && parts[1]) {
    const game = games.value.find((item) => item.key === parts[1])
    if (game) {
      context.value = game.key
      page.value = parts[2] === 'status' ? 'status' : 'mods'
      return
    }
  }

  context.value = 'home'
  page.value = parts[0] === 'home' && parts[1] ? parts[1] : 'overview'
}

watch([context, page], () => {
  const next = context.value === 'home' ? `#/home/${page.value}` : `#/game/${context.value}/${page.value}`
  if (location.hash !== next) {
    history.replaceState(null, '', next)
  }
})

function selectContext(key: string) {
  context.value = key
  page.value = key === 'home' ? 'overview' : 'mods'
}

/** 顶部 10px 是隐形拖动区：没有标题栏时仍要能移动窗口，双击等于最大化。 */
function onDragStrip(event: MouseEvent) {
  if (event.detail === 2) {
    void windowApi.toggleMaximize()
    return
  }

  void windowApi.drag()
}
</script>

<template>
  <div class="relative flex h-full flex-col overflow-hidden bg-background">
    <!-- 去掉标题栏后，用一条不会被内容占用的顶部窄带承担拖动 -->
    <div data-rrm-drag-strip class="absolute inset-x-0 top-0 z-40 h-2.5" @mousedown="onDragStrip" />

    <WindowControls />

    <div class="flex min-h-0 flex-1">
      <Rail
        :games="games"
        :presets="presets"
        :icons="icons"
        :download="download"
        :version="info?.version ?? null"
        :context="context"
        @select="selectContext"
        @register-preset="registerPreset"
      />
      <Sidebar :games="games" :context="context" :page="page" @navigate="page = $event" />

      <main class="flex min-w-0 flex-1 flex-col">
        <!-- 内容上方留出约 65px 的空白带：拖动窗口 + 放浮动按钮，不占用内容面板 -->
        <div data-rrm-drag-strip class="h-14 shrink-0" @mousedown="onDragStrip" />

        <div class="flex min-h-0 flex-1 flex-col px-2 pb-2 pt-2">
          <div class="flex min-h-0 flex-1 flex-col overflow-hidden rounded-xl border border-border/60 bg-card/25">
            <div v-if="error" class="border-b border-destructive/40 bg-destructive/10 px-6 py-2 text-xs text-destructive">
              连接宿主失败：{{ error }}
            </div>

            <template v-if="context === 'home'">
              <HomeView v-if="page === 'overview'" @select-game="selectContext" />
              <GamesView v-else-if="page === 'games'" />
              <SettingsView
                v-else
                :info="info"
                :presets="presets"
                :games="games"
                @changed="reloadGames"
                @register-preset="registerPreset"
              />
            </template>

            <template v-else>
              <ModsView v-if="page === 'mods'" :key="context" :game-key="context" />
              <StatusView v-else :key="context" :game-key="context" />
            </template>
          </div>
        </div>
      </main>
    </div>
  </div>
</template>
