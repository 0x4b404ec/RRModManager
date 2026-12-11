<script setup lang="ts">
import { ref, watch, onMounted, onUnmounted } from 'vue'
import { rpc } from '../rpc'
import type { StatusReport } from '../types'

const props = defineProps<{ gameKey: string | null }>()

const status = ref<StatusReport | null>(null)
const error = ref<string | null>(null)
const loading = ref(false)

async function load() {
  if (!props.gameKey) {
    status.value = null
    return
  }

  loading.value = true
  error.value = null
  try {
    status.value = await rpc.call<StatusReport>('status.get', { gameKey: props.gameKey })
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    loading.value = false
  }
}

watch(() => props.gameKey, load, { immediate: true })

// 导入/部署/卸载完成后自动刷新，不需要手动点。
const onChanged = () => void load()
onMounted(() => window.addEventListener('rrm:changed', onChanged))
onUnmounted(() => window.removeEventListener('rrm:changed', onChanged))

function stateLabel(state: string) {
  return state === 'ok' ? '正常' : state === 'missing' ? '缺失' : '被改动'
}

function stateClass(state: string) {
  return state === 'ok'
    ? 'text-muted-foreground'
    : state === 'missing'
      ? 'text-destructive'
      : 'text-primary'
}
</script>

<template>
  <section class="flex h-full flex-col">
    <header class="flex items-center gap-3 border-b border-border px-6 py-4 pr-40">
      <div>
        <h1 class="text-lg font-semibold">部署状态</h1>
        <p class="text-xs text-muted-foreground">受管文件与磁盘的差异；被改动过的文件卸载时不会被删</p>
      </div>
      <button class="ml-auto rounded-md border border-border px-3 py-1.5 text-sm hover:bg-accent" @click="load">
        刷新
      </button>
    </header>

    <div v-if="!gameKey" class="px-6 py-10 text-sm text-muted-foreground">先在左下角选择一个游戏。</div>
    <div v-else-if="loading" class="px-6 py-10 text-sm text-muted-foreground">加载中…</div>
    <div v-else-if="error" class="px-6 py-10 text-sm text-destructive">{{ error }}</div>

    <div v-else-if="status" class="flex-1 overflow-auto px-6 py-4">
      <div class="grid grid-cols-4 gap-3">
        <div class="rounded-lg border border-border bg-card p-4">
          <div class="text-xs text-muted-foreground">启用 mod</div>
          <div class="mt-1 text-2xl font-semibold">{{ status.enabledMods }}</div>
        </div>
        <div class="rounded-lg border border-border bg-card p-4">
          <div class="text-xs text-muted-foreground">受管文件</div>
          <div class="mt-1 text-2xl font-semibold">{{ status.totalTracked }}</div>
        </div>
        <div class="rounded-lg border border-border bg-card p-4">
          <div class="text-xs text-muted-foreground">缺失</div>
          <div class="mt-1 text-2xl font-semibold" :class="status.missing > 0 ? 'text-destructive' : ''">
            {{ status.missing }}
          </div>
        </div>
        <div class="rounded-lg border border-border bg-card p-4">
          <div class="text-xs text-muted-foreground">被改动</div>
          <div class="mt-1 text-2xl font-semibold" :class="status.modified > 0 ? 'text-primary' : ''">
            {{ status.modified }}
          </div>
        </div>
      </div>

      <div
        v-if="status.pendingTransaction"
        class="mt-4 rounded-md border border-destructive/40 bg-destructive/10 px-4 py-3 text-sm text-destructive"
      >
        存在未完成事务，请先恢复后再操作。
      </div>

      <div
        v-if="status.warnings?.length"
        class="mt-4 rounded-md border border-primary/30 bg-primary/10 px-4 py-3 text-xs text-primary"
      >
        <div v-for="warning in status.warnings" :key="warning" class="mb-1 last:mb-0">
          {{ warning }}
        </div>
      </div>

      <p class="mt-4 text-xs text-muted-foreground">
        {{ status.deployedAt ? `上次部署：${new Date(status.deployedAt).toLocaleString()}` : '尚未部署' }}
      </p>

      <table v-if="status.files.length > 0" class="mt-4 w-full border-collapse text-sm">
        <thead class="text-left text-xs text-muted-foreground">
          <tr>
            <th class="py-2 font-medium">文件</th>
            <th class="py-2 font-medium">来源 mod</th>
            <th class="py-2 font-medium">状态</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="file in status.files" :key="file.path" class="border-t border-border/60">
            <td class="py-1.5 font-mono text-xs">{{ file.path }}</td>
            <td class="py-1.5 font-mono text-xs text-muted-foreground">{{ file.modId }}</td>
            <td class="py-1.5 text-xs" :class="stateClass(file.state)">{{ stateLabel(file.state) }}</td>
          </tr>
        </tbody>
      </table>
    </div>
  </section>
</template>
