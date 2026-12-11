<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { ArrowRight, Layers, Gamepad2, AlertTriangle } from '@lucide/vue'
import { rpc } from '../rpc'
import type { GameDefinition, StagedMod } from '../types'

const emit = defineEmits<{ (event: 'selectGame', key: string): void }>()

const games = ref<GameDefinition[]>([])
const mods = ref<StagedMod[]>([])
const error = ref<string | null>(null)

/** 与 mod 库列表一致：同一 bundleId 的多个变体只算一个条目。 */
const modCount = computed(() => {
  const bundles = new Set<string>()
  let count = 0
  for (const mod of mods.value) {
    if (mod.bundleId) {
      if (bundles.has(mod.bundleId)) continue
      bundles.add(mod.bundleId)
    }
    count++
  }
  return count
})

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
          <div class="mt-1 text-3xl font-semibold">{{ modCount }}</div>
          <div class="mt-1 text-xs text-muted-foreground">每个游戏有独立的 mod 与下载目录</div>
        </div>
      </div>

      <div class="mt-6 rounded-xl border border-border/70 bg-card/40">
        <div class="border-b border-border/70 px-5 py-3 text-sm font-medium">我的游戏</div>

        <div v-if="games.length === 0" class="px-5 py-12 text-center">
          <Layers class="mx-auto size-6 text-muted-foreground" />
          <p class="mt-3 text-sm">还没有注册游戏</p>
          <p class="mt-1 text-xs text-muted-foreground">
            到「设置 → 支持的游戏」选择目录即可添加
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
