<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { ArrowRight, Layers, Gamepad2, AlertTriangle } from '@lucide/vue'
import { rpc } from '../rpc'
import type { GameDefinition, StagedMod } from '../types'

const emit = defineEmits<{ (event: 'selectGame', key: string): void }>()

const games = ref<GameDefinition[]>([])
const mods = ref<StagedMod[]>([])
const error = ref<string | null>(null)

onMounted(async () => {
  try {
    games.value = await rpc.call<GameDefinition[]>('games.list')
    mods.value = await rpc.call<StagedMod[]>('mods.list')
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
  }
})
</script>

<template>
  <section class="flex h-full flex-col">
    <header class="border-b border-border/70 px-8 py-6 pr-40">
      <div class="flex items-center gap-3">
        <div class="flex size-11 items-center justify-center rounded-xl bg-primary/15">
          <Gamepad2 class="size-6 text-primary" />
        </div>
        <div>
          <h1 class="text-xl font-semibold">概览</h1>
          <p class="text-sm text-muted-foreground">选择左侧或下方的游戏，管理它的 mod 与部署状态。</p>
        </div>
      </div>
    </header>

    <div class="flex-1 overflow-auto px-8 py-6">
      <p v-if="error" class="text-sm text-destructive">{{ error }}</p>

      <div class="grid grid-cols-2 gap-4">
        <div class="rounded-xl border border-border/70 bg-card/60 p-5">
          <div class="text-xs text-muted-foreground">已注册游戏</div>
          <div class="mt-1 text-3xl font-semibold">{{ games.length }}</div>
          <div class="mt-1 text-xs text-muted-foreground">受管路径白名单按游戏独立配置</div>
        </div>
        <div class="rounded-xl border border-border/70 bg-card/60 p-5">
          <div class="text-xs text-muted-foreground">库里的 mod</div>
          <div class="mt-1 text-3xl font-semibold">{{ mods.length }}</div>
          <div class="mt-1 text-xs text-muted-foreground">库是全局的，启用状态按游戏区分</div>
        </div>
      </div>

      <div class="mt-6 rounded-xl border border-border/70 bg-card/40">
        <div class="border-b border-border/70 px-5 py-3 text-sm font-medium">我的游戏</div>

        <div v-if="games.length === 0" class="px-5 py-12 text-center">
          <Layers class="mx-auto size-6 text-muted-foreground" />
          <p class="mt-3 text-sm">还没有注册游戏</p>
          <p class="mt-1 text-xs text-muted-foreground">
            命令行执行 <code class="rounded bg-muted px-1.5 py-0.5">rrm game add re4 --dir &lt;目录&gt; --preset re4</code>
          </p>
        </div>

        <button
          v-for="game in games"
          :key="game.key"
          class="flex w-full items-center gap-3 px-5 py-3 text-left transition-colors hover:bg-accent/40"
          @click="emit('selectGame', game.key)"
        >
          <div class="flex size-9 items-center justify-center rounded-lg bg-muted text-sm font-semibold">
            {{ game.displayName.slice(0, 1).toUpperCase() }}
          </div>
          <div class="min-w-0">
            <div class="truncate text-sm font-medium">{{ game.displayName }}</div>
            <div class="truncate font-mono text-[11px] text-muted-foreground">{{ game.gameDirectory }}</div>
          </div>
          <span class="ml-auto rounded-full border border-border px-2 py-0.5 text-[11px] text-muted-foreground">
            {{ game.mode }}
          </span>
          <span v-if="game.requiresReframework" class="flex items-center gap-1 text-[11px] text-primary">
            <AlertTriangle class="size-3.5" />
            REFramework
          </span>
          <ArrowRight class="size-4 text-muted-foreground" />
        </button>
      </div>
    </div>
  </section>
</template>
