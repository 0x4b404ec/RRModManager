<script setup lang="ts">
import { computed } from 'vue'
import { ListChecks, Trash2, Loader2, CheckCircle2, AlertCircle, Clock, Pause, Play, X, FolderOpen } from '@lucide/vue'
import { rpc } from '../rpc'
import type { DownloadItem } from '../types'

const props = defineProps<{ items: DownloadItem[] }>()
const emit = defineEmits<{ (event: 'changed'): void }>()

const active = computed(() => props.items.filter((item) => item.status === 'running' || item.status === 'queued'))

function percent(item: DownloadItem) {
  if (!item.total) return null
  return Math.min(100, Math.round((item.received / item.total) * 100))
}

function formatBytes(bytes: number) {
  if (bytes >= 1 << 30) return `${(bytes / (1 << 30)).toFixed(2)} GB`
  if (bytes >= 1 << 20) return `${(bytes / (1 << 20)).toFixed(1)} MB`
  if (bytes >= 1 << 10) return `${(bytes / (1 << 10)).toFixed(0)} KB`
  return `${bytes} B`
}

function progressDetail(item: DownloadItem) {
  if (item.status !== 'running') return ''
  if (item.total) {
    return `${formatBytes(item.received)} / ${formatBytes(item.total)}`
  }
  return item.received > 0 ? `已下载 ${formatBytes(item.received)}` : '连接中…'
}

function statusText(item: DownloadItem) {
  switch (item.status) {
    case 'queued':
      return '排队中'
    case 'running':
      return percent(item) === null ? '下载中…' : `下载中 ${percent(item)}%`
    case 'done':
      return item.version ? `已完成 v${item.version}` : '已完成'
    case 'cancelled':
      return '已取消'
    case 'paused':
      return '已暂停'
    default:
      return '失败'
  }
}

async function pause(item: DownloadItem) {
  await rpc.call('downloads.pause', { id: item.id })
  emit('changed')
}

async function resume(item: DownloadItem) {
  await rpc.call('downloads.resume', { id: item.id })
  emit('changed')
}

async function cancel(item: DownloadItem) {
  await rpc.call('downloads.cancel', { id: item.id })
  emit('changed')
}

function openFolder(item: DownloadItem) {
  if (!item.savedArchive) return
  const index = Math.max(item.savedArchive.lastIndexOf('\\'), item.savedArchive.lastIndexOf('/'))
  const directory = index > 0 ? item.savedArchive.slice(0, index) : item.savedArchive
  void rpc.call('shell.openPath', { path: directory })
}

async function clearFinished() {
  await rpc.call('downloads.clear')
  emit('changed')
}
</script>

<template>
  <section class="flex h-full flex-col">
    <header class="flex items-center gap-3 border-b border-border/70 px-8 py-5 pr-40">
      <div class="flex size-11 items-center justify-center rounded-xl bg-muted">
        <ListChecks class="size-6 text-muted-foreground" />
      </div>
      <div>
        <h1 class="text-xl font-semibold">下载中心</h1>
        <p class="text-sm text-muted-foreground">
          共 {{ items.length }} 条 · 进行中 {{ active.length }} · 按加入顺序逐个下载
        </p>
      </div>
      <button
        class="ml-auto inline-flex items-center gap-1.5 rounded-md border border-border px-3 py-1.5 text-xs hover:bg-accent disabled:opacity-40"
        :disabled="items.length === 0"
        @click="clearFinished"
      >
        <Trash2 class="size-3.5" /> 清除已结束
      </button>
    </header>

    <div v-if="items.length === 0" class="px-8 py-12 text-sm text-muted-foreground">
      还没有下载任务。在 Nexus 点「Mod manager download」或从 nxm:// 链接进来，任务会排到这里。
    </div>

    <div v-else class="flex-1 overflow-auto px-8 py-4">
      <div v-for="item in items" :key="item.id" class="mb-2 rounded-lg border border-border/70 bg-card/40 p-3">
        <div class="flex items-center gap-2">
          <Loader2 v-if="item.status === 'running'" class="size-4 animate-spin text-primary" />
          <Clock v-else-if="item.status === 'queued'" class="size-4 text-muted-foreground" />
          <CheckCircle2 v-else-if="item.status === 'done'" class="size-4 text-primary" />
          <AlertCircle v-else class="size-4 text-destructive" />

          <span class="truncate text-sm font-medium">{{ item.label }}</span>
          <span class="ml-auto text-xs text-muted-foreground">{{ statusText(item) }}</span>

          <div class="ml-2 flex items-center gap-1">
            <button
              v-if="item.status === 'running'"
              class="icon-action"
              title="暂停（保留已下载部分，可续传）"
              @click="pause(item)"
            >
              <Pause class="size-3.5" />
            </button>
            <button
              v-if="item.status === 'paused' || item.status === 'failed' || item.status === 'cancelled'"
              class="icon-action"
              title="继续 / 重试"
              @click="resume(item)"
            >
              <Play class="size-3.5" />
            </button>
            <button
              v-if="item.status === 'done' && item.savedArchive"
              class="icon-action"
              title="打开下载所在文件夹"
              @click="openFolder(item)"
            >
              <FolderOpen class="size-3.5" />
            </button>
            <button
              v-if="item.status === 'running' || item.status === 'queued'"
              class="icon-action text-destructive"
              title="取消并清理未完成的文件"
              @click="cancel(item)"
            >
              <X class="size-3.5" />
            </button>
          </div>
        </div>

        <div v-if="item.status === 'running'" class="mt-2">
          <div class="h-1 overflow-hidden rounded-full bg-border">
            <div
              class="h-full rounded-full bg-primary transition-all"
              :style="{ width: percent(item) === null ? '35%' : `${percent(item)}%` }"
            />
          </div>
          <div class="mt-1 flex justify-between text-[11px] text-muted-foreground">
            <span>{{ progressDetail(item) }}</span>
            <span v-if="percent(item) !== null" class="text-primary">{{ percent(item) }}%</span>
          </div>
        </div>

        <p v-if="item.error" class="mt-1.5 text-xs text-destructive">{{ item.error }}</p>
        <p v-else-if="item.note" class="mt-1.5 text-xs text-muted-foreground">注意：{{ item.note }}</p>
      </div>
    </div>
  </section>
</template>

<style scoped>
.icon-action {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 1.6rem;
  height: 1.6rem;
  border-radius: 0.25rem;
  color: var(--muted-foreground);
}

.icon-action:hover {
  background: var(--accent);
  color: var(--foreground);
}
</style>
