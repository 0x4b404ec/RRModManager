<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import {
  AlertTriangle,
  ArrowRight,
  CheckCircle2,
  Gamepad2,
  HardDrive,
  Layers,
  Settings,
} from '@lucide/vue'
import { rpc } from '../rpc'
import type { GameDefinition, StagedMod } from '../types'
import { formatBytes } from '../format'

const emit = defineEmits<{
  (event: 'selectGame', key: string): void
  (event: 'openSettings'): void
}>()
const props = defineProps<{
  games: GameDefinition[]
  icons: Record<string, string>
}>()

const mods = ref<StagedMod[]>([])
const error = ref<string | null>(null)
const modsLoading = ref(true)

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

const enabledCount = computed(
  () => mods.value.filter((mod) => mod.enabled && !mod.isDummy).length,
)

/** 合集变体共享一个压缩包，体积只算一次。 */
const libraryBytes = computed(() => {
  const packages = new Set<string>()
  let total = 0
  for (const mod of mods.value) {
    if (mod.packagePath) {
      const key = mod.packagePath.toLowerCase()
      if (packages.has(key)) continue
      packages.add(key)
      total += mod.packageBytes ?? 0
    } else {
      total += mod.totalBytes ?? mod.files?.reduce((sum, file) => sum + file.size, 0) ?? 0
    }
  }
  return total
})

const problemGameCount = computed(
  () => props.games.filter((game) => gameStatuses(game).length > 0).length,
)

const heroSummary = computed(() => {
  if (props.games.length === 0) {
    return '从添加第一款游戏开始，RRModManager 会帮你把 mod 放到正确的位置。'
  }

  if (modsLoading.value) {
    return `已接入 ${props.games.length} 款游戏，正在读取 mod 库…`
  }

  return `已接入 ${props.games.length} 款游戏，管理 ${modCount.value} 个 mod；${enabledCount.value} 个正在启用。`
})

const stats = computed(() => [
  {
    label: '游戏',
    value: String(props.games.length),
    hint: '已注册游戏；受管路径按游戏独立配置',
    icon: Gamepad2,
  },
  {
    label: 'Mod',
    value: modsLoading.value ? '—' : String(modCount.value),
    hint: '库里的 mod；合集按一个条目计算',
    icon: Layers,
  },
  {
    label: '已启用',
    value: modsLoading.value ? '—' : String(enabledCount.value),
    hint: '已启用 mod 数量；启用后即写入游戏目录',
    icon: CheckCircle2,
  },
  {
    label: '库体积',
    value: modsLoading.value ? '—' : formatBytes(libraryBytes.value),
    hint: '库内压缩包与目录总大小；合集共享包只算一次',
    icon: HardDrive,
  },
])

function enabledCountFor(gameKey: string) {
  return mods.value.filter((mod) => mod.gameKey === gameKey && mod.enabled && !mod.isDummy).length
}

function modeBadgeClass(mode: string) {
  switch (mode) {
    case 'pakMods':
      return 'border-primary/40 bg-primary/15 text-primary'
    case 'loose':
      return 'border-info/40 bg-info/15 text-info'
    case 'plugins':
      return 'border-violet/40 bg-violet/15 text-violet'
    default:
      return 'border-border bg-muted/60 text-muted-foreground'
  }
}

interface GameStatus {
  label: string
  danger: boolean
}

function gameStatuses(game: GameDefinition): GameStatus[] {
  const statuses: GameStatus[] = []
  if (game.directoryMissing) statuses.push({ label: '目录缺失', danger: true })
  if (game.reframeworkMissing) statuses.push({ label: 'REFramework 缺失', danger: false })
  if (game.looseFileLoaderDisabled) statuses.push({ label: '松散加载未开启', danger: false })
  if (game.bepInExMissing) statuses.push({ label: 'BepInEx 缺失', danger: false })
  return statuses
}

function modeLabel(mode: string) {
  const labels: Record<string, string> = {
    pakMods: 'PAK',
    loose: '松散文件',
    plugins: 'BepInEx',
    basic: '基础',
  }
  return labels[mode] ?? mode
}

onMounted(async () => {
  try {
    mods.value = await rpc.call<StagedMod[]>('mods.list')
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    modsLoading.value = false
  }
})
</script>

<template>
  <section class="flex h-full flex-col">
    <div class="flex-1 overflow-auto px-6 py-6 lg:px-8">
      <div class="mx-auto max-w-6xl space-y-5">
        <div class="relative overflow-hidden rounded-2xl border border-border/70 bg-card/60 p-6 sm:p-7">
          <div class="pointer-events-none absolute -right-20 -top-24 size-64 rounded-full bg-primary/10 blur-3xl" />
          <div class="pointer-events-none absolute -bottom-28 left-1/3 size-64 rounded-full bg-primary/5 blur-3xl" />

          <div class="relative flex flex-wrap items-center gap-5">
            <img
              src="/rrmark.png"
              alt=""
              class="size-14 shrink-0 rounded-2xl shadow-lg ring-1 ring-border/60"
            />
            <div class="min-w-0 flex-1">
              <p class="text-[11px] font-medium tracking-[0.24em] text-primary">RRMODMANAGER</p>
              <h1 class="mt-1 text-2xl font-semibold tracking-tight">控制台</h1>
              <p class="mt-1.5 max-w-xl text-sm leading-relaxed text-muted-foreground">
                {{ heroSummary }}
              </p>
            </div>
            <div class="hidden shrink-0 rounded-xl border border-border/60 bg-background/40 px-4 py-3 text-right sm:block">
              <div class="text-[11px] text-muted-foreground">运行状态</div>
              <div class="mt-1 text-sm font-semibold" :class="problemGameCount > 0 ? 'text-warning' : 'text-muted-foreground'">
                {{ problemGameCount > 0 ? `${problemGameCount} 款待处理` : '全部就绪' }}
              </div>
            </div>
          </div>
        </div>

        <div v-if="error" class="flex items-start gap-2 rounded-xl border border-destructive/40 bg-destructive/10 px-4 py-3 text-sm text-destructive">
          <AlertTriangle class="mt-0.5 size-4 shrink-0" />
          <span>{{ error }}</span>
        </div>

        <div class="grid grid-cols-2 gap-3 lg:grid-cols-4">
          <div
            v-for="stat in stats"
            :key="stat.label"
            class="cursor-help rounded-xl border border-border/70 bg-card/60 p-4"
            :title="stat.hint"
            :aria-label="`${stat.label}：${stat.value}（${stat.hint}）`"
          >
            <div class="flex items-center gap-2 text-xs text-muted-foreground">
              <component :is="stat.icon" class="size-4" />
              {{ stat.label }}
            </div>
            <div class="mt-2 truncate text-2xl font-semibold">{{ stat.value }}</div>
          </div>
        </div>

        <div>
          <div class="mb-3 flex items-end justify-between gap-3">
            <div>
              <h2 class="text-base font-semibold">我的游戏</h2>
              <p class="mt-0.5 text-xs text-muted-foreground">
                点击卡片进入 mod 库
                <span v-if="problemGameCount > 0"> · {{ problemGameCount }} 款需要处理</span>
              </p>
            </div>
            <span class="shrink-0 rounded-full border border-border bg-card/40 px-2.5 py-1 text-[11px] text-muted-foreground">
              {{ games.length }} 款
            </span>
          </div>

          <div v-if="games.length === 0" class="rounded-2xl border border-dashed border-border/80 bg-card/30 px-6 py-14 text-center">
            <div class="mx-auto flex size-16 items-center justify-center rounded-2xl bg-primary/10 ring-1 ring-primary/20">
              <Gamepad2 class="size-7 text-primary" />
            </div>
            <h3 class="mt-4 text-base font-semibold">还没有添加游戏</h3>
            <p class="mt-1 text-sm text-muted-foreground">
              从「设置 → 支持的游戏」选择游戏目录，首页就会出现入口。
            </p>
            <button
              class="mt-5 inline-flex items-center gap-1.5 rounded-lg bg-primary px-3.5 py-2 text-xs font-medium text-primary-foreground transition-opacity hover:opacity-90"
              @click="emit('openSettings')"
            >
              <Settings class="size-3.5" />
              去设置添加
            </button>
          </div>

          <div v-else class="grid grid-cols-1 gap-3 lg:grid-cols-2">
            <button
              v-for="game in games"
              :key="game.key"
              class="group min-w-0 rounded-xl border border-border/70 bg-card/60 p-4 text-left transition-all hover:-translate-y-0.5 hover:border-primary/40 hover:bg-card hover:shadow-lg hover:shadow-black/10"
              @click="emit('selectGame', game.key)"
            >
              <div class="flex items-start gap-3">
                <img
                  v-if="icons[game.key]"
                  :src="icons[game.key]"
                  :alt="game.displayName"
                  class="size-12 shrink-0 rounded-xl bg-muted object-contain p-1"
                />
                <div
                  v-else
                  class="flex size-12 shrink-0 items-center justify-center rounded-xl bg-primary/10 text-base font-semibold text-primary ring-1 ring-primary/15"
                >
                  {{ game.displayName.slice(0, 1).toUpperCase() }}
                </div>

                <div class="min-w-0 flex-1">
                  <div class="flex min-w-0 items-center gap-2">
                    <span class="truncate text-sm font-semibold">{{ game.displayName }}</span>
                  </div>
                  <p class="mt-1 truncate font-mono text-[11px] text-muted-foreground" :title="game.gameDirectory">
                    {{ game.gameDirectory }}
                  </p>
                </div>

                <ArrowRight class="mt-0.5 size-4 shrink-0 text-muted-foreground transition-transform group-hover:translate-x-0.5 group-hover:text-primary" />
              </div>

              <div class="mt-3 flex flex-wrap items-center gap-1.5">
                <span
                  class="inline-flex items-center gap-1 rounded-full border px-2 py-0.5 text-[11px] font-medium leading-none"
                  :class="modeBadgeClass(game.mode)"
                >
                  {{ modeLabel(game.mode) }}
                </span>
                <span
                  v-for="status in gameStatuses(game)"
                  :key="status.label"
                  class="inline-flex items-center gap-1 rounded-full border px-2 py-0.5 text-[11px] font-medium leading-none"
                  :class="status.danger
                    ? 'border-destructive/40 bg-destructive/15 text-destructive'
                    : 'border-warning/40 bg-warning/15 text-warning'"
                >
                  <AlertTriangle class="size-3" />
                  {{ status.label }}
                </span>
                <span
                  v-if="gameStatuses(game).length === 0"
                  class="inline-flex items-center gap-1 rounded-full border border-success/40 bg-success/15 px-2 py-0.5 text-[11px] font-medium leading-none text-success"
                >
                  <CheckCircle2 class="size-3" />
                  就绪
                </span>
                <span
                  v-if="enabledCountFor(game.key) > 0"
                  class="inline-flex items-center gap-1 rounded-full border border-success/40 bg-success/15 px-2 py-0.5 text-[11px] font-medium leading-none text-success"
                >
                  <Layers class="size-3" />
                  已启用 {{ enabledCountFor(game.key) }} 个 Mod
                </span>
              </div>
            </button>
          </div>
        </div>
      </div>
    </div>
  </section>
</template>
