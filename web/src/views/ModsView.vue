<script setup lang="ts">
import { computed, ref } from 'vue'
import { rpc } from '../rpc'
import type { StagedMod } from '../types'

const props = defineProps<{ gameKey: string | null }>()

const mods = ref<StagedMod[]>([])
const loading = ref(false)
const error = ref<string | null>(null)
const filter = ref('')

async function load() {
  loading.value = true
  error.value = null
  try {
    mods.value = await rpc.call<StagedMod[]>('mods.list', { gameKey: props.gameKey })
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    loading.value = false
  }
}

void load()

const visible = computed(() => {
  const keyword = filter.value.trim().toLowerCase()
  if (!keyword) {
    return mods.value
  }

  return mods.value.filter(
    (mod) => mod.name.toLowerCase().includes(keyword) || mod.id.toLowerCase().includes(keyword),
  )
})

const totalBytes = computed(() => mods.value.reduce((sum, mod) => sum + mod.files.reduce((s, f) => s + f.size, 0), 0))

function formatSize(bytes: number) {
  if (bytes >= 1 << 30) return `${(bytes / (1 << 30)).toFixed(2)} GB`
  if (bytes >= 1 << 20) return `${(bytes / (1 << 20)).toFixed(1)} MB`
  if (bytes >= 1 << 10) return `${(bytes / (1 << 10)).toFixed(1)} KB`
  return `${bytes} B`
}
</script>

<template>
  <section class="flex h-full flex-col">
    <header class="flex items-center gap-3 border-b border-border px-6 py-4 pr-40">
      <div>
        <h1 class="text-lg font-semibold">mod 库</h1>
        <p class="text-xs text-muted-foreground">
          {{ mods.length }} 个 mod · {{ formatSize(totalBytes) }} · 库是全局的，启用状态按游戏区分
        </p>
      </div>
      <input
        v-model="filter"
        placeholder="筛选名称或 id…"
        class="ml-auto w-64 rounded-md border border-border bg-background px-3 py-1.5 text-sm outline-none focus:ring-1 focus:ring-ring"
      />
      <button class="rounded-md border border-border px-3 py-1.5 text-sm hover:bg-accent" @click="load">刷新</button>
    </header>

    <div v-if="loading" class="px-6 py-10 text-sm text-muted-foreground">加载中…</div>
    <div v-else-if="error" class="px-6 py-10 text-sm text-destructive">{{ error }}</div>
    <div v-else-if="visible.length === 0" class="px-6 py-10 text-sm text-muted-foreground">
      还没有导入 mod。用 <code class="rounded bg-muted px-1.5 py-0.5">rrm import &lt;压缩包&gt; --game {{ gameKey ?? '&lt;key&gt;' }}</code> 导入。
    </div>

    <div v-else class="flex-1 overflow-auto">
      <table class="w-full border-collapse text-sm">
        <thead class="sticky top-0 bg-card text-left text-xs text-muted-foreground">
          <tr>
            <th class="px-6 py-2 font-medium">名称</th>
            <th class="px-3 py-2 font-medium">版本</th>
            <th class="px-3 py-2 font-medium">文件</th>
            <th class="px-3 py-2 font-medium">大小</th>
            <th class="px-3 py-2 font-medium">来源</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="mod in visible" :key="mod.id" class="border-t border-border/60 hover:bg-accent/40">
            <td class="px-6 py-2">
              <div class="font-medium">{{ mod.name }}</div>
              <div class="font-mono text-xs text-muted-foreground">{{ mod.id }}</div>
            </td>
            <td class="px-3 py-2 text-muted-foreground">{{ mod.version ?? '—' }}</td>
            <td class="px-3 py-2 text-muted-foreground">{{ mod.files.length }}</td>
            <td class="px-3 py-2 text-muted-foreground">{{ formatSize(mod.files.reduce((s, f) => s + f.size, 0)) }}</td>
            <td class="px-3 py-2 text-xs text-muted-foreground">
              {{ mod.nexus ? 'Nexus' : '本地导入' }}
            </td>
          </tr>
        </tbody>
      </table>
    </div>
  </section>
</template>
