<script setup lang="ts">
import { Settings, FolderTree, Info } from '@lucide/vue'
import type { AppInfo } from '../types'

defineProps<{ info: AppInfo | null }>()
</script>

<template>
  <section class="flex h-full flex-col">
    <header class="border-b border-border/70 px-8 py-6 pr-40">
      <div class="flex items-center gap-3">
        <div class="flex size-11 items-center justify-center rounded-xl bg-muted">
          <Settings class="size-6 text-muted-foreground" />
        </div>
        <div>
          <h1 class="text-xl font-semibold">设置</h1>
          <p class="text-sm text-muted-foreground">P1 只展示运行时信息；数据目录、Nexus key、更新在 P3 接。</p>
        </div>
      </div>
    </header>

    <div class="flex-1 space-y-4 overflow-auto px-8 py-6">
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
          <li>P2：导入、启用排序、部署/卸载、profile</li>
          <li>P3：Nexus 搜索与安装、设置项可写、更新检查</li>
          <li>P4：GUI 发布包与自更新</li>
        </ul>
      </div>
    </div>
  </section>
</template>
