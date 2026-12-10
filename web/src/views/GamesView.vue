<script setup lang="ts">
import { rpc } from '../rpc'
import type { GameDefinition } from '../types'
import { ref, onMounted } from 'vue'

const games = ref<GameDefinition[]>([])
const error = ref<string | null>(null)

onMounted(async () => {
  try {
    games.value = await rpc.call<GameDefinition[]>('games.list')
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
  }
})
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
        </div>
      </article>
    </div>
  </section>
</template>
