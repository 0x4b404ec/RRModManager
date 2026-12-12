<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import WindowControls from './components/WindowControls.vue'
import Rail from './components/Rail.vue'
import Sidebar from './components/Sidebar.vue'
import HomeView from './views/HomeView.vue'
import GamesView from './views/GamesView.vue'
import ModsView from './views/ModsView.vue'
import StatusView from './views/StatusView.vue'
import SettingsView from './views/SettingsView.vue'
import DownloadsView from './views/DownloadsView.vue'
import ConfirmDialog from './components/ui/ConfirmDialog.vue'
import { rpc, windowApi } from './rpc'
import type { AppInfo, DownloadItem, GameDefinition, PresetInfo, ThemeMode } from './types'

const context = ref('home')
const page = ref('overview')
const games = ref<GameDefinition[]>([])
const presets = ref<PresetInfo[]>([])
const icons = ref<Record<string, string>>({})
const downloads = ref<DownloadItem[]>([])
const activeDownloads = computed(
  () => downloads.value.filter((item) => item.status === 'running' || item.status === 'queued').length,
)
const currentGame = computed(() => games.value.find((game) => game.key === context.value) ?? null)
const missingGame = computed(() => games.value.find((game) => game.directoryMissing) ?? null)
const missingPromptOpen = ref(false)
const missingPromptChecked = ref(false)
const missingError = ref<string | null>(null)
const removeGameTarget = ref<GameDefinition | null>(null)

const downloadPercent = computed(() => {
  const running = downloads.value.find(
    (item) => item.status === 'running' && item.total && item.total > 0,
  )
  return running ? Math.min(100, Math.round((running.received / running.total!) * 100)) : null
})
const info = ref<AppInfo | null>(null)
const error = ref<string | null>(null)
const themeMode = ref<ThemeMode>('system')
const dark = ref(true)
const railOrder = ref<string[]>([])
const themeMedia = window.matchMedia('(prefers-color-scheme: dark)')

function applyTheme(mode: ThemeMode, notifyHost = true) {
  themeMode.value = mode
  const effectiveDark = mode === 'dark' || (mode === 'system' && themeMedia.matches)
  dark.value = effectiveDark
  document.documentElement.classList.toggle('dark', effectiveDark)
  if (notifyHost) {
    void rpc.call('window.setTheme', { dark: effectiveDark }).catch(() => {})
  }
}

async function setTheme(mode: ThemeMode) {
  applyTheme(mode)
  try {
    await rpc.call('ui.settings.set', { theme: mode })
  } catch {
    // 设置保存失败不阻塞主题切换。
  }
}

function toggleTheme() {
  void setTheme(dark.value ? 'light' : 'dark')
}

function resetTheme() {
  void setTheme('system')
}

function setRailOrder(order: string[]) {
  railOrder.value = order
  void rpc.call('ui.settings.set', { railOrder: order }).catch(() => {})
}

function pruneRailOrder() {
  const valid = new Set<string>([
    ...games.value.map((game) => `game:${game.key}`),
    ...presets.value
      .filter((preset) => preset.pinned && !preset.registered)
      .map((preset) => `preset:${preset.id}`),
  ])
  const next = railOrder.value.filter((id) => valid.has(id))
  if (next.length !== railOrder.value.length) {
    setRailOrder(next)
  }
}

function onSystemThemeChanged() {
  if (themeMode.value === 'system') {
    applyTheme('system')
  }
}

onMounted(async () => {
  const timingStart = performance.now()
  const timings: Record<string, number> = {}

  async function timed<T>(name: string, task: Promise<T>): Promise<T> {
    const start = performance.now()
    const result = await task
    timings[name] = Math.round(performance.now() - start)
    return result
  }

  rpc.onNotification((notification) => {
    if (notification.method === 'downloads.state') {
      downloads.value = (notification.params.items as DownloadItem[]) ?? []
    }
  })

  try {
    const [appInfo, gameList, presetList, uiSettings] = await Promise.all([
      timed('app.info', rpc.call<AppInfo>('app.info')),
      timed('games.list', rpc.call<GameDefinition[]>('games.list')),
      timed('games.presets', rpc.call<PresetInfo[]>('games.presets')),
      timed('ui.settings', rpc.call<{ theme?: ThemeMode; railOrder?: string[] }>('ui.settings.get')),
    ])
    info.value = appInfo
    games.value = gameList
    presets.value = presetList
    // 启动时只自动提示一次；「稍后」后用户仍可在游戏页处理。
    if (!missingPromptChecked.value) {
      missingPromptChecked.value = true
      missingPromptOpen.value = gameList.some((game) => game.directoryMissing)
    }
    applyTheme(uiSettings.theme ?? 'system')
    railOrder.value = uiSettings.railOrder ?? []
    pruneRailOrder()
    themeMedia.addEventListener('change', onSystemThemeChanged)
    // 窗口控制是宿主能力：这里顺带验证宿主注册了 window.*，缺了就是装配错误。
    await timed('window.state', windowApi.state())
    applyHash()
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    // 宿主 --self-test 依赖这两个标记：桥是否通、首屏是否加载完。
    window.__rrmError = error.value
    ;(window as Window & { __rrmTimings?: Record<string, number> }).__rrmTimings = {
      ...timings,
      total: Math.round(performance.now() - timingStart),
    }
    window.__rrmReady = true
  }

  // 图标、下载状态不阻塞首屏；它们到达后各自更新。
  void loadIcons()
  void reloadDownloads()

  // 导入/部署/下载完成都走这个事件：刷新游戏图标与下载状态。
  window.addEventListener('rrm:changed', () => {
    void reloadGames().then(pruneRailOrder)
    void reloadDownloads()
  })
})

onBeforeUnmount(() => {
  themeMedia.removeEventListener('change', onSystemThemeChanged)
})

async function reloadDownloads() {
  const result = await rpc.call<{ items: DownloadItem[] }>('downloads.list')
  downloads.value = result.items
}

async function reloadGames() {
  const [gameList, presetList] = await Promise.all([
    rpc.call<GameDefinition[]>('games.list'),
    rpc.call<PresetInfo[]>('games.presets'),
  ])
  games.value = gameList
  presets.value = presetList
  if (missingPromptOpen.value && !gameList.some((game) => game.directoryMissing)) {
    missingPromptOpen.value = false
  }
  await loadIcons()
}

function missingGameMessage(game: GameDefinition) {
  return [
    `「${game.displayName}」的游戏目录不存在：`,
    game.gameDirectory,
    '',
    '可以重新选择目录，或注销这个游戏。删除只清空启用集合和部署记录，本地 mod 库、预览和译文缓存保留。',
  ].join('\n')
}

function removeGameMessage(game: GameDefinition) {
  return [
    `将注销「${game.displayName}」并从游戏列表移除。`,
    '',
    '启用集合、manifest 和事务日志会清空；本地 mod 库、预览和译文缓存保留。',
    '游戏目录缺失，已部署文件不会由本工具清理；重新添加同一游戏后需要重新启用 mod。',
  ].join('\n')
}

async function relocateMissingGame() {
  const game = missingGame.value
  if (!game) return
  missingError.value = null
  try {
    const directory = await rpc.call<string | null>('file.pickFolder')
    if (!directory) return
    await rpc.call('games.setDirectory', { gameKey: game.key, directory })
    await reloadGames().then(pruneRailOrder)
    if (!missingGame.value) {
      missingPromptOpen.value = false
    }
  } catch (caught) {
    missingError.value = caught instanceof Error ? caught.message : String(caught)
  }
}

function askRemoveMissingGame() {
  missingError.value = null
  removeGameTarget.value = missingGame.value
}

async function confirmRemoveMissingGame() {
  const game = removeGameTarget.value
  removeGameTarget.value = null
  if (!game) return
  missingError.value = null
  try {
    await rpc.call('games.remove', { gameKey: game.key })
    await reloadGames().then(pruneRailOrder)
    if (!missingGame.value) {
      missingPromptOpen.value = false
    }
  } catch (caught) {
    missingError.value = caught instanceof Error ? caught.message : String(caught)
  }
}

function dismissMissingPrompt() {
  missingPromptOpen.value = false
  missingError.value = null
}

async function loadIcons() {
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

  if (parts[0] === 'downloads') {
    context.value = 'home'
    page.value = 'downloads'
    return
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

function openDownloads() {
  context.value = 'home'
  page.value = 'downloads'
}

function openSettings() {
  context.value = 'home'
  page.value = 'settings'
}

/** 设置/下载中心是全局页：从游戏上下文点进来时先切回 Home。 */
function onNavigate(next: string) {
  if (next === 'settings' || next === 'downloads') {
    context.value = 'home'
  }

  page.value = next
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
        :download-active="activeDownloads > 0"
        :download-count="activeDownloads"
        :download-percent="downloadPercent"
        :version="info?.version ?? null"
        :context="context"
        :theme-mode="themeMode"
        :dark="dark"
        :rail-order="railOrder"
        @select="selectContext"
        @register-preset="registerPreset"
        @open-downloads="openDownloads"
        @open-settings="openSettings"
        @toggle-theme="toggleTheme"
        @reset-theme="resetTheme"
        @reorder-rail="setRailOrder"
      />
      <Sidebar
        :games="games"
        :context="context"
        :page="page"
        :download-count="activeDownloads"
        @navigate="onNavigate"
      />

      <main class="flex min-w-0 flex-1 flex-col">
        <!-- 内容上方留出约 65px 的空白带：拖动窗口 + 放浮动按钮，不占用内容面板 -->
        <div data-rrm-drag-strip class="h-14 shrink-0" @mousedown="onDragStrip" />

        <div class="flex min-h-0 flex-1 flex-col px-2 pb-2 pt-2">
          <div class="flex min-h-0 flex-1 flex-col overflow-hidden rounded-xl border border-border/60 bg-card/25">
            <div v-if="error" class="border-b border-destructive/40 bg-destructive/10 px-6 py-2 text-xs text-destructive">
              连接宿主失败：{{ error }}
            </div>

            <template v-if="context === 'home'">
              <HomeView
                v-if="page === 'overview'"
                :games="games"
                :icons="icons"
                @select-game="selectContext"
                @open-settings="openSettings"
              />
              <GamesView v-else-if="page === 'games'" />
              <DownloadsView v-else-if="page === 'downloads'" :items="downloads" @changed="reloadDownloads" />
              <SettingsView
                v-else
                :info="info"
                :presets="presets"
                :games="games"
                :theme-mode="themeMode"
                @changed="reloadGames"
                @register-preset="registerPreset"
                @set-theme="setTheme"
              />
            </template>

            <template v-else>
              <DownloadsView v-if="page === 'downloads'" :items="downloads" @changed="reloadDownloads" />
              <ModsView
                v-else-if="page === 'mods'"
                :key="context"
                :game-key="context"
                :reframework-missing="currentGame?.reframeworkMissing === true"
                :reframework-channel-stale="currentGame?.reframeworkChannelStale === true"
                :loose-file-loader-disabled="currentGame?.looseFileLoaderDisabled === true"
                :bepinex-missing="currentGame?.bepInExMissing === true"
                :game-directory="currentGame?.gameDirectory"
              />
              <StatusView v-else :key="context" :game-key="context" />
            </template>
          </div>
        </div>
      </main>
    </div>

    <ConfirmDialog
      v-if="missingPromptOpen && missingGame && !removeGameTarget"
      title="游戏目录缺失"
      :message="missingGameMessage(missingGame)"
      confirm-label="重新选择目录"
      cancel-label="稍后"
      secondary-label="删除游戏"
      secondary-danger
      :error="missingError"
      @confirm="relocateMissingGame"
      @secondary="askRemoveMissingGame"
      @cancel="dismissMissingPrompt"
    />

    <ConfirmDialog
      v-if="removeGameTarget"
      title="删除游戏"
      :message="removeGameMessage(removeGameTarget)"
      confirm-label="删除游戏"
      danger
      :error="missingError"
      @cancel="removeGameTarget = null"
      @confirm="confirmRemoveMissingGame"
    />
  </div>
</template>
