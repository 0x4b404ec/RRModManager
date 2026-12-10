<script setup lang="ts">
import { rpc } from '../rpc'
import type { GameDefinition } from '../types'
import { ref, onMounted } from 'vue'

const games = ref<GameDefinition[]>([])
const error = ref<string | null>(null)
const steamBusy = ref<string | null>(null)
const steamNote = ref<string | null>(null)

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
      还没有注册游戏。命令行：<code class="rounded bg-muted px-1.5 py-0.5">rrm game add re4 --dir &lt;目录&gt; --preset re4</code>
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
          <button class="ml-auto shrink-0 rounded border border-destructive/50 px-2 py-0.5 hover:bg-destructive/10" @click="chooseDirectory(game)">
            重新选择目录
          </button>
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
            下载目录
          </button>
        </div>

        <p v-if="game.steamAppId" class="mt-1 font-mono text-[11px] text-muted-foreground">
          Steam AppID {{ game.steamAppId }}
        </p>
        <p v-if="steamNote" class="mt-1 text-[11px] text-muted-foreground">{{ steamNote }}</p>
      </article>
    </div>
  </section>
</template>
