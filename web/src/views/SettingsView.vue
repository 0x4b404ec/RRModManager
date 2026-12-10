<script setup lang="ts">
import { computed, ref } from 'vue'
import { Settings, FolderTree, Info, Gamepad2, Plus, RefreshCw, Download, RotateCw } from '@lucide/vue'
import { rpc, windowApi } from '../rpc'
import { runJob, type JobProgress } from '../jobs'
import type { AppInfo, GameDefinition, PresetInfo } from '../types'

const props = defineProps<{ info: AppInfo | null; presets: PresetInfo[]; games: GameDefinition[] }>()
const emit = defineEmits<{
  (event: 'changed'): void
  (event: 'registerPreset', presetId: string): void
}>()

const pinnedCount = computed(() => props.presets.filter((preset) => preset.pinned && !preset.registered).length)

interface UpdateCheck {
  current: string
  latest: string
  isNewer: boolean
  tagName: string
  releaseUrl: string
  notes?: string | null
  distribution: string
  canSelfUpdate: boolean
}

const update = ref<UpdateCheck | null>(null)
const updateError = ref<string | null>(null)
const checking = ref(false)
const updateJob = ref<JobProgress | null>(null)
const appliedVersion = ref<string | null>(null)

async function checkUpdate() {
  checking.value = true
  updateError.value = null
  try {
    update.value = await rpc.call<UpdateCheck>('update.check')
  } catch (caught) {
    updateError.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    checking.value = false
  }
}

async function applyUpdate() {
  updateError.value = null
  appliedVersion.value = null
  try {
    const result = await runJob<{ updated: boolean; version: string }>('update.apply', {}, (progress) => {
      updateJob.value = progress
    })
    if (result.updated) {
      appliedVersion.value = result.version
    }
  } catch (caught) {
    updateError.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    updateJob.value = null
  }
}

function gameFor(preset: PresetInfo) {
  return props.games.find((game) => game.presetId === preset.id) ?? null
}

function modeLabel(mode: string) {
  return mode === 'pakMods' ? 'pak' : mode === 'loose' ? '松散文件' : mode
}

async function togglePinned(preset: PresetInfo) {
  await rpc.call('games.setPinned', { presetId: preset.id, pinned: !preset.pinned })
  emit('changed')
}
</script>

<template>
  <section class="flex h-full flex-col">
    <header class="shrink-0 border-b border-border/70 px-8 py-6 pr-40">
      <div class="flex items-center gap-3">
        <div class="flex size-11 items-center justify-center rounded-xl bg-muted">
          <Settings class="size-6 text-muted-foreground" />
        </div>
        <div>
          <h1 class="text-xl font-semibold">设置</h1>
          <p class="text-sm text-muted-foreground">支持的游戏可以在左栏预置，点一下就选目录添加。</p>
        </div>
      </div>
    </header>

    <div class="flex-1 space-y-4 overflow-auto px-8 py-6">
      <div class="rounded-xl border border-border/70 bg-card/50">
        <div class="flex items-center gap-2 border-b border-border/70 px-5 py-3">
          <Gamepad2 class="size-4 text-muted-foreground" />
          <span class="text-sm font-medium">支持的游戏</span>
          <span class="text-xs text-muted-foreground">左栏当前预置 {{ pinnedCount }} 个</span>
        </div>

        <div class="divide-y divide-border/60">
          <div v-for="preset in presets" :key="preset.id" class="flex items-center gap-3 px-5 py-3">
            <div class="flex size-8 items-center justify-center rounded-md bg-muted text-xs font-semibold">
              {{ preset.displayName.slice(0, 1) }}
            </div>

            <div class="min-w-0">
              <div class="flex items-center gap-2">
                <span class="truncate text-sm font-medium">{{ preset.displayName }}</span>
                <span class="rounded-full border border-border px-1.5 py-0.5 text-[10px] text-muted-foreground">
                  {{ modeLabel(preset.mode) }}
                </span>
              </div>
              <div class="truncate font-mono text-[11px] text-muted-foreground">
                {{ preset.nexusDomain ?? preset.id }}
              </div>
            </div>

            <span
              v-if="gameFor(preset)"
              class="ml-auto max-w-[240px] truncate rounded bg-muted px-1.5 py-0.5 font-mono text-[11px] text-muted-foreground"
              :title="gameFor(preset)?.gameDirectory"
            >
              已添加 · {{ gameFor(preset)?.key }}
            </span>
            <button
              v-else
              class="ml-auto inline-flex items-center gap-1 rounded-md border border-border px-2 py-1 text-[11px] hover:bg-accent"
              @click="emit('registerPreset', preset.id)"
            >
              <Plus class="size-3" /> 选择目录
            </button>

            <label
              class="flex w-32 items-center justify-end gap-2 text-[11px] text-muted-foreground"
              :class="gameFor(preset) ? 'opacity-40' : ''"
              :title="gameFor(preset) ? '已添加的游戏始终显示在左栏' : '未添加时是否在左栏显示入口'"
            >
              显示在左栏
              <input
                type="checkbox"
                class="size-4 accent-[var(--primary)]"
                :checked="preset.pinned"
                :disabled="!!gameFor(preset)"
                @change="togglePinned(preset)"
              />
            </label>
          </div>
        </div>
      </div>

      <div class="rounded-xl border border-border/70 bg-card/50 p-5">
        <div class="mb-3 flex items-center gap-2 text-sm font-medium">
          <RefreshCw class="size-4 text-muted-foreground" />
          更新
          <span class="ml-auto text-xs text-muted-foreground">
            当前 {{ info?.version ?? '—' }} · {{ update?.distribution ?? info?.distribution }}
          </span>
        </div>

        <div class="flex flex-wrap items-center gap-2">
          <button
            class="inline-flex items-center gap-1.5 rounded-md border border-border px-3 py-1.5 text-xs hover:bg-accent disabled:opacity-40"
            :disabled="checking || !!updateJob"
            @click="checkUpdate"
          >
            <RefreshCw class="size-3.5" :class="checking ? 'animate-spin' : ''" />
            {{ checking ? '检查中…' : '检查更新' }}
          </button>

          <button
            v-if="update?.isNewer"
            class="inline-flex items-center gap-1.5 rounded-md bg-primary px-3 py-1.5 text-xs text-primary-foreground disabled:opacity-40"
            :disabled="!update.canSelfUpdate || !!updateJob || !!appliedVersion"
            @click="applyUpdate"
          >
            <Download class="size-3.5" />
            {{ updateJob ? '更新中…' : `更新到 ${update.latest}` }}
          </button>

          <button
            v-if="appliedVersion"
            class="inline-flex items-center gap-1.5 rounded-md bg-primary px-3 py-1.5 text-xs text-primary-foreground"
            @click="windowApi.restart()"
          >
            <RotateCw class="size-3.5" />
            重启生效
          </button>
        </div>

        <p v-if="update" class="mt-2 text-xs">
          <span v-if="!update.isNewer" class="text-muted-foreground">已是最新版本。</span>
          <span v-else-if="!update.canSelfUpdate" class="text-primary">
            发现 {{ update.latest }}，但当前是本地构建（{{ update.distribution }}），无法自更新，请手动下载。
          </span>
          <span v-else class="text-muted-foreground">发现 {{ update.latest }}（{{ update.tagName }}）。</span>
        </p>
        <p v-if="appliedVersion" class="mt-1 text-xs text-primary">已替换为 {{ appliedVersion }}，重启后生效。</p>
        <p v-if="updateJob" class="mt-2 text-xs text-muted-foreground">
          {{ updateJob.stage }}{{ updateJob.message ? ' · ' + updateJob.message : '' }}
        </p>
        <p v-if="updateError" class="mt-2 text-xs text-destructive">{{ updateError }}</p>
      </div>

      <div class="rounded-xl border border-border/70 bg-card/50 p-5">
        <div class="mb-3 flex items-center gap-2 text-sm font-medium">
          <Info class="size-4 text-muted-foreground" />
          运行时
        </div>
        <dl class="grid grid-cols-[8rem_1fr] gap-y-2 text-sm">
          <dt class="text-muted-foreground">版本</dt>
          <dd class="font-mono text-xs">{{ info?.version ?? '—' }}</dd>
          <dt class="text-muted-foreground">分发形态</dt>
          <dd class="font-mono text-xs">{{ info?.distribution ?? '—' }}</dd>
          <dt class="text-muted-foreground">更新源</dt>
          <dd class="font-mono text-xs">0x4b404ec/RRModManager</dd>
        </dl>
      </div>

      <div class="rounded-xl border border-border/70 bg-card/50 p-5">
        <div class="mb-2 flex items-center gap-2 text-sm font-medium">
          <FolderTree class="size-4 text-muted-foreground" />
          数据目录
        </div>
        <p class="break-all font-mono text-xs text-muted-foreground">{{ info?.dataRoot ?? '—' }}</p>
        <p class="mt-2 text-xs text-muted-foreground">
          便携存储：数据放在程序目录下的 data/，不写用户目录；命令行可用 --root 指定其它位置。
        </p>
      </div>

      <div class="rounded-xl border border-dashed border-border/70 p-5">
        <div class="text-sm font-medium">未接入（后续阶段）</div>
        <ul class="mt-2 list-disc space-y-1 pl-5 text-xs text-muted-foreground">
          <li>P3：Nexus 搜索与安装、设置项可写、更新检查</li>
          <li>P4：GUI 发布包与自更新</li>
        </ul>
      </div>
    </div>
  </section>
</template>
