<script setup lang="ts">
import { rpc } from '../rpc'
import type { GameDefinition } from '../types'
import { ref, onMounted } from 'vue'
import ConfirmDialog from '../components/ui/ConfirmDialog.vue'

const games = ref<GameDefinition[]>([])
const error = ref<string | null>(null)
const steamBusy = ref<string | null>(null)
const steamNote = ref<string | null>(null)
const removeTarget = ref<GameDefinition | null>(null)

async function load() {
  games.value = await rpc.call<GameDefinition[]>('games.list')
}

onMounted(async () => {
  try {
    await load()
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
  }
})

function openGameFolder(game: GameDefinition) {
  void rpc.call('shell.openGameFolder', { gameKey: game.key })
}

function openDownloads(game: GameDefinition) {
  void rpc.call('shell.openDownloads', { gameKey: game.key })
}

/** 目录被移动/换盘后重选：只改配置，不动已暂存的 mod。 */
async function chooseDirectory(game: GameDefinition) {
  const directory = await rpc.call<string | null>('file.pickFolder')
  if (!directory) return

  try {
    await rpc.call('games.setDirectory', { gameKey: game.key, directory })
    await load()
    window.dispatchEvent(new CustomEvent('rrm:changed'))
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
  }
}

function removeMessage(game: GameDefinition) {
  return [
    `将注销「${game.displayName}」并从游戏列表移除。`,
    '',
    '启用集合、manifest 和事务日志会清空；本地 mod 库、预览和译文缓存保留。',
    '游戏目录缺失，已部署文件不会由本工具清理；重新添加同一游戏后可继续使用 mod 库，但需要重新启用。',
  ].join('\n')
}

/** 目录缺失时允许注销游戏；状态清空但不动 mod 库。 */
async function confirmRemoveGame() {
  const game = removeTarget.value
  removeTarget.value = null
  if (!game) return

  try {
    await rpc.call('games.remove', { gameKey: game.key })
    await load()
    window.dispatchEvent(new CustomEvent('rrm:changed'))
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
  }
}

/** 从游戏目录反查 Steam AppID，抓商店方形图标当左栏图标。 */
async function detectSteam(game: GameDefinition) {
  steamBusy.value = game.key
  steamNote.value = null
  try {
    const result = await rpc.call<{ found: boolean; appId?: string | null; name?: string | null; hasIcon?: boolean }>(
      'steam.detect',
      { gameKey: game.key },
    )
    if (!result.found) {
      steamNote.value = `没找到 ${game.displayName} 的 AppID（目录里没有 steam_appid.txt，Steam 库清单也没匹配到）`
      return
    }

    steamNote.value =
      `AppID ${result.appId}` +
      (result.name ? ' · ' + result.name : '') +
      (result.hasIcon ? ' · 已获取商店方形图标' : ' · 图标下载失败（可能是网络），暂时仍用 exe 图标')

    await load()
    window.dispatchEvent(new CustomEvent('rrm:changed'))
  } catch (caught) {
    steamNote.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    steamBusy.value = null
  }
}
</script>

<template>
  <section class="flex h-full flex-col">
    <header class="border-b border-border px-6 py-4 pr-40">
      <h1 class="text-lg font-semibold">游戏</h1>
      <p class="text-xs text-muted-foreground">受管路径决定 mod 能写到哪里；越界会在部署前被整单拒绝</p>
    </header>

    <div v-if="error" class="px-6 py-10 text-sm text-destructive">{{ error }}</div>
    <div v-else-if="games.length === 0" class="px-6 py-10 text-sm text-muted-foreground">
      还没有注册游戏。到「设置 → 支持的游戏」选择目录添加。
    </div>

    <div v-else class="flex-1 space-y-3 overflow-auto px-6 py-4">
      <article v-for="game in games" :key="game.key" class="rounded-lg border border-border bg-card p-4">
        <div class="flex items-baseline gap-2">
          <h2 class="font-medium">{{ game.displayName }}</h2>
          <span class="font-mono text-xs text-muted-foreground">{{ game.key }}</span>
          <span class="ml-auto rounded-full border border-border px-2 py-0.5 text-xs text-muted-foreground">
            {{ game.mode }}
          </span>
        </div>
        <p class="mt-1 truncate font-mono text-xs text-muted-foreground">{{ game.gameDirectory }}</p>
        <div
          v-if="game.directoryMissing"
          class="mt-2 flex items-center gap-2 rounded-md border border-destructive/40 bg-destructive/10 px-3 py-1.5 text-xs text-destructive"
        >
          <span class="truncate">这个目录不存在（可能换盘或移动了）</span>
          <div class="ml-auto flex shrink-0 gap-1.5">
            <button class="rounded border border-destructive/50 px-2 py-0.5 hover:bg-destructive/10" @click="chooseDirectory(game)">
              重新选择目录
            </button>
            <button class="rounded border border-destructive/50 px-2 py-0.5 text-destructive hover:bg-destructive/20" @click="removeTarget = game">
              删除游戏
            </button>
          </div>
        </div>
        <div class="mt-3 flex flex-wrap gap-1.5">
          <span
            v-for="path in game.managedPaths"
            :key="path"
            class="rounded bg-muted px-1.5 py-0.5 font-mono text-xs text-muted-foreground"
          >
            {{ path }}
          </span>
          <span v-if="game.requiresReframework" class="rounded bg-primary/15 px-1.5 py-0.5 text-xs text-primary">
            需要 REFramework
          </span>
          <button
            class="rounded border border-border px-2 py-0.5 text-xs hover:bg-accent disabled:opacity-40"
            :disabled="steamBusy === game.key"
            @click="detectSteam(game)"
          >
            {{ steamBusy === game.key ? '识别中…' : '识别 Steam' }}
          </button>

          <button class="rounded border border-border px-2 py-0.5 text-xs hover:bg-accent" @click="openGameFolder(game)">
            游戏目录
          </button>
          <button class="rounded border border-border px-2 py-0.5 text-xs hover:bg-accent" @click="openDownloads(game)">
            mod 目录
          </button>
        </div>

        <p v-if="game.steamAppId" class="mt-1 font-mono text-[11px] text-muted-foreground">
          Steam AppID {{ game.steamAppId }}
        </p>
        <p v-if="steamNote" class="mt-1 text-[11px] text-muted-foreground">{{ steamNote }}</p>
      </article>
    </div>

    <ConfirmDialog
      v-if="removeTarget"
      title="删除游戏"
      :message="removeMessage(removeTarget)"
      confirm-label="删除游戏"
      danger
      @cancel="removeTarget = null"
      @confirm="confirmRemoveGame"
    />
  </section>
</template>
