<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref } from 'vue'
import {
  AlertTriangle,
  ExternalLink,
  FileArchive,
  FolderOpen,
  Minus,
  MoreHorizontal,
  Pencil,
  Play,
  Plus,
  RefreshCw,
  RotateCcw,
  Trash2,
  X,
  ChevronDown,
} from '@lucide/vue'
import { openExternal, rpc } from '../rpc'
import { runJob, type JobProgress } from '../jobs'
import { formatBytes as formatSize } from '../format'
import type { FluffyCandidate, ModUpdateInfo, StagedMod } from '../types'
import Progress from '../components/ui/Progress.vue'
import ConfirmDialog from '../components/ui/ConfirmDialog.vue'

const props = defineProps<{
  gameKey: string | null
  reframeworkMissing?: boolean
  reframeworkChannelStale?: boolean
  looseFileLoaderDisabled?: boolean
  bepinexMissing?: boolean
  gameDirectory?: string
}>()

const reframeworkDownloadUrl = 'https://github.com/praydog/REFramework/releases/latest'

const mods = ref<StagedMod[]>([])
const loading = ref(false)
const error = ref<string | null>(null)
const filter = ref('')

/** mod 行悬停预览：350ms 延迟、图片按 modId 缓存（null 表示没有预览）。 */
const hoverPreview = ref<{ src: string; x: number; y: number } | null>(null)
const previewCache = new Map<string, string | null>()
let previewHoverTimer: number | null = null
let previewHoverKey: string | null = null
let previewHoverX = 0
let previewHoverY = 0
const PREVIEW_SIZE = 240
const PREVIEW_GAP = 18
const PREVIEW_MARGIN = 12
const importMenuOpen = ref(false)
const job = ref<(JobProgress & { label: string }) | null>(null)
const gameRunning = ref(false)
let gameRunningTimer: number | null = null

/** 双击标题进入重命名：只改显示名，不重新部署。 */
const editingId = ref<string | null>(null)
const editingName = ref('')

/** mod 行右键菜单（宿主已关闭 WebView2 默认菜单）。 */
const menu = ref<{ x: number; y: number; row: ModRow } | null>(null)

/** 应用内确认框；替代 window.confirm，统一深色样式。 */
const confirmDialog = ref<{
  title: string
  message: string
  confirmLabel: string
  danger: boolean
  action: () => Promise<void>
} | null>(null)

/** 合集选项很多时按名称过滤；空字符串表示不过滤。 */
const bundleFilter = ref('')

/** Fluffy 合集：启用某个变体时弹窗选择选项；Dummymod 用于二级分组。 */
const bundlePicker = ref<{
  bundleName: string
  members: StagedMod[]
  selected: string[]
  previews: Record<string, string>
  hovered: StagedMod | null
  expanded: Record<string, boolean>
} | null>(null)

/**
 * 选项标题/描述的译文。只在悬停同一 mod 时显示；
 * 首次翻译先确认联网，结果由 Core 按源文缓存，不是每次点击都请求。
 */
const translation = ref<{
  modId: string
  title: string
  description: string
  showOriginal: boolean
  awaitingConfirm: boolean
} | null>(null)
const translating = ref(false)
const translateError = ref('')
const translateNoticeAccepted = ref(false)
const batchTranslating = ref(false)
const batchCancelRequested = ref(false)
const batchTranslateNoticeAccepted = ref(false)
const batchConfirmOpen = ref(false)
const batchDone = ref(0)
const batchTotal = ref(0)
const batchFailed = ref(0)
const batchNote = ref('')
let translationLookupSeq = 0

/** 与 Core 的 TranslationService.IsMostlyChinese 同一判定：主要是中文就不显示翻译按钮。 */
function isMostlyChinese(text: string): boolean {
  let letters = 0
  let cjk = 0
  for (const character of text) {
    if (!/\p{L}/u.test(character)) continue
    letters++
    if (character >= '\u4e00' && character <= '\u9fff') cjk++
  }
  return letters > 0 && cjk * 2 >= letters
}

function sourceTextFor(mod: StagedMod) {
  return {
    title: (mod.variantName ?? mod.name ?? '').trim(),
    description: (mod.description ?? '').trim(),
  }
}

const hoveredSourceText = computed(() => {
  const mod = bundlePicker.value?.hovered
  return mod ? sourceTextFor(mod) : { title: '', description: '' }
})

const hoveredTranslationActive = computed(() => {
  const mod = bundlePicker.value?.hovered
  return !!mod && translation.value?.modId === mod.id
})

const hoveredTitle = computed(() => {
  const mod = bundlePicker.value?.hovered
  if (!mod) return ''
  if (hoveredTranslationActive.value && !translation.value?.showOriginal) {
    return translation.value?.title ?? ''
  }
  return hoveredSourceText.value.title
})

const hoveredDescription = computed(() => {
  if (hoveredTranslationActive.value && !translation.value?.showOriginal) {
    return translation.value?.description || '没有说明'
  }
  return hoveredSourceText.value.description || '没有说明'
})

const hoveredTranslatable = computed(() => {
  const text = `${hoveredSourceText.value.title}\n${hoveredSourceText.value.description}`.trim()
  return text.length > 0 && !isMostlyChinese(text)
})

function batchDescriptionItems(members: StagedMod[]) {
  const items: Array<{ modId: string; text: string }> = []
  for (const member of members) {
    if (member.isDummy) continue
    const text = (member.description ?? '').trim()
    if (!text || isMostlyChinese(text)) continue
    items.push({ modId: member.id, text })
  }
  return items
}

const batchCandidateCount = computed(() =>
  batchDescriptionItems(bundlePicker.value?.members ?? []).length,
)

const batchConfirmMessage = computed(
  () =>
    `将把当前合集 ${batchCandidateCount.value} 条备注发送到 MyMemory 在线翻译。` +
    '已缓存或主要是中文的备注会直接跳过；翻译期间可以随时停止。',
)

function hoverBundleRow(mod: StagedMod) {
  const changed = bundlePicker.value?.hovered?.id !== mod.id
  if (bundlePicker.value) {
    bundlePicker.value.hovered = mod
  }

  translateError.value = ''
  if (changed) {
    translation.value = null
    void loadCachedTranslation(mod)
  }
}

/** 缓存命中时默认显示译文；只查本地缓存，不触发网络。 */
async function loadCachedTranslation(mod: StagedMod) {
  const gameKey = props.gameKey
  if (!gameKey) return

  const source = sourceTextFor(mod)
  if (!source.title && !source.description) return

  const seq = ++translationLookupSeq
  try {
    const cached = await rpc.call<{
      title?: string | null
      description?: string | null
    }>('text.cachedTranslation', { gameKey, modId: mod.id })

    if (seq !== translationLookupSeq ||
        bundlePicker.value?.hovered?.id !== mod.id ||
        translation.value !== null) {
      return
    }

    const titleReady = !source.title || !!cached.title
    const descriptionReady = !source.description || !!cached.description
    // “翻译全部备注”只写 description 缓存，因此描述已翻译就允许默认显示译文；
    // 只有标题缓存而没有描述缓存时仍保持原文，避免半翻译状态。
    const descriptionTranslated = !!source.description && !!cached.description
    if (!cached.title && !cached.description) {
      return
    }
    if (!descriptionTranslated && !(titleReady && descriptionReady)) {
      return
    }

    translation.value = {
      modId: mod.id,
      title: cached.title || source.title,
      description: cached.description || source.description,
      showOriginal: false,
      awaitingConfirm: false,
    }
  } catch {
    // 缓存查询失败按未翻译处理，不阻塞原文显示和手动翻译。
  }
}

function startTranslation() {
  const mod = bundlePicker.value?.hovered
  if (!mod || translating.value || batchTranslating.value) return
  translationLookupSeq++
  translateError.value = ''
  if (translateNoticeAccepted.value) {
    void runTranslation()
    return
  }
  translation.value = {
    modId: mod.id,
    title: hoveredSourceText.value.title,
    description: hoveredSourceText.value.description,
    showOriginal: false,
    awaitingConfirm: true,
  }
}

async function confirmTranslation() {
  translateNoticeAccepted.value = true
  await runTranslation()
}

async function runTranslation() {
  const mod = bundlePicker.value?.hovered
  if (!mod || translating.value) return
  const source = hoveredSourceText.value
  translating.value = true
  translateError.value = ''
  try {
    const [title, description] = await Promise.all([
      source.title
        ? rpc.call<{ text: string }>('text.translate', {
            gameKey: props.gameKey,
            modId: mod.id,
            field: 'title',
            text: source.title,
          })
        : Promise.resolve({ text: '' }),
      source.description
        ? rpc.call<{ text: string }>('text.translate', {
            gameKey: props.gameKey,
            modId: mod.id,
            field: 'description',
            text: source.description,
          })
        : Promise.resolve({ text: '' }),
    ])
    // 请求期间可能已悬停到别的选项，结果只回填给发起时的 mod。
    if (bundlePicker.value?.hovered?.id !== mod.id) return
    translation.value = {
      modId: mod.id,
      title: title.text || source.title,
      description: description.text || source.description,
      showOriginal: false,
      awaitingConfirm: false,
    }
  } catch (caught) {
    if (bundlePicker.value?.hovered?.id !== mod.id) return
    translation.value = null
    translateError.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    translating.value = false
  }
}

function toggleTranslationOriginal() {
  if (translation.value) {
    translation.value.showOriginal = !translation.value.showOriginal
  }
}

function requestBatchTranslation() {
  if (!bundlePicker.value || batchTranslating.value || batchCandidateCount.value === 0) {
    return
  }

  if (!batchTranslateNoticeAccepted.value) {
    batchConfirmOpen.value = true
    return
  }

  void runBatchTranslation()
}

async function confirmBatchTranslation() {
  batchTranslateNoticeAccepted.value = true
  batchConfirmOpen.value = false
  await runBatchTranslation()
}

async function runBatchTranslation() {
  const picker = bundlePicker.value
  if (!picker || batchTranslating.value) return
  const items = batchDescriptionItems(picker.members)
  if (items.length === 0) return

  batchTranslating.value = true
  batchCancelRequested.value = false
  batchDone.value = 0
  batchTotal.value = items.length
  batchFailed.value = 0
  batchNote.value = ''
  try {
    for (const item of items) {
      if (batchCancelRequested.value || bundlePicker.value !== picker) break
      try {
        await rpc.call<{ text: string }>('text.translate', {
          gameKey: props.gameKey,
          modId: item.modId,
          field: 'description',
          text: item.text,
        })
      } catch {
        batchFailed.value++
      }
      batchDone.value++
    }

    if (bundlePicker.value !== picker) return
    if (batchCancelRequested.value) {
      batchNote.value = `已停止：完成 ${batchDone.value}/${batchTotal.value}，失败 ${batchFailed.value}`
    } else if (batchFailed.value > 0) {
      batchNote.value = `完成 ${batchDone.value}/${batchTotal.value}，失败 ${batchFailed.value}；再点一次会跳过已缓存项`
    } else {
      batchNote.value = `已处理 ${batchDone.value} 条备注，结果已缓存`
    }

    if (translation.value === null && bundlePicker.value.hovered) {
      void loadCachedTranslation(bundlePicker.value.hovered)
    }
  } finally {
    batchTranslating.value = false
  }
}

interface PickerNode {
  mod: StagedMod
  children: PickerNode[]
}

/** 按 AddonFor 把合集成员组织成二级列表；Dummymod 作为分组标题，不参与勾选。 */
const bundleTree = computed(() => {
  const picker = bundlePicker.value
  if (!picker) {
    return { title: '', top: [] as PickerNode[] }
  }

  const byName = new Map<string, StagedMod>()
  for (const member of picker.members) {
    const name = (member.variantName ?? '').trim().toLowerCase()
    if (name) {
      byName.set(name, member)
    }
  }

  const children = new Map<string, StagedMod[]>()
  const roots: StagedMod[] = []
  for (const member of picker.members) {
    const parentName = (member.addonFor ?? '').trim().toLowerCase()
    const parent = parentName ? byName.get(parentName) : undefined
    if (parent && parent.id !== member.id) {
      const list = children.get(parentName) ?? []
      list.push(member)
      children.set(parentName, list)
    } else {
      roots.push(member)
    }
  }

  const sortMembers = (list: StagedMod[]) => [...list].sort(compareMembers)

  const build = (mod: StagedMod): PickerNode => {
    const key = (mod.variantName ?? '').trim().toLowerCase()
    return {
      mod,
      children: sortMembers(children.get(key) ?? []).map(build),
    }
  }

  // 最上层通常是 Dummymod 基座：把它当标题，列表从它的子项开始（1)、2!、3!、4!、可选 addon）。
  const base = roots.find(
    (mod) => mod.isDummy && (children.get((mod.variantName ?? '').trim().toLowerCase())?.length ?? 0) > 0,
  ) ?? roots.find((mod) => mod.isDummy)

  const top = base
    ? [
        ...sortMembers(children.get((base.variantName ?? '').trim().toLowerCase()) ?? []),
        ...roots.filter((mod) => mod.id !== base.id),
      ]
    : sortMembers(roots)

  const unique = new Map<string, StagedMod>()
  for (const mod of top) {
    unique.set(mod.id, mod)
  }

  return {
    title: base?.variantName ?? picker.bundleName,
    top: [...unique.values()].map(build),
  }
})

function variantLabel(mod: StagedMod) {
  return (mod.variantName ?? mod.name).trim()
}

function variantOrder(mod: StagedMod) {
  const folder = (mod.sourcePath ?? '').split(/[\\/]/).filter(Boolean).pop() ?? ''
  const label = variantLabel(mod)
  const match = label.match(/^(\d+)/) ?? folder.match(/^(\d+)/)
  return match ? Number(match[1]) * 1000 : 100000
}

function compareMembers(a: StagedMod, b: StagedMod) {
  const byPrefix = variantOrder(a) - variantOrder(b)
  return byPrefix !== 0
    ? byPrefix
    : variantLabel(a).localeCompare(variantLabel(b), undefined, { numeric: true, sensitivity: 'base' })
}

/** 分组文件夹的 2! / 3! 前缀；用于在二级菜单标题上标出来。 */
function groupPrefix(mod: StagedMod) {
  const folder = (mod.sourcePath ?? '').split(/[\\/]/).filter(Boolean).pop() ?? ''
  const match = folder.match(/^(\d+!)/)
  return match ? match[1] : ''
}

interface PickerRow {
  mod: StagedMod
  depth: number
  hasChildren: boolean
  /** 该分组下已选中的节点数；分组行用它显示"部分选中"提示。 */
  selectedCount: number
}

/** 把树拍平成带缩进的行；分组展开时才输出子项。 */
const bundleRows = computed<PickerRow[]>(() => {
  if (!bundlePicker.value) {
    return []
  }

  const selected = new Set(bundlePicker.value.selected)

  // 只统计实际可勾选的节点；Dummymod 只做分组，本身没有选择语义。
  const countSelected = (node: PickerNode): number =>
    (node.mod.isDummy ? 0 : selected.has(node.mod.id) ? 1 : 0) +
    node.children.reduce((sum, child) => sum + countSelected(child), 0)

  const rows: PickerRow[] = []
  const keyword = bundleFilter.value.trim().toLowerCase()
  const matches = (node: PickerNode): boolean =>
    variantLabel(node.mod).toLowerCase().includes(keyword) ||
    node.children.some((child) => matches(child))

  const walk = (nodes: PickerNode[], depth: number) => {
    for (const node of nodes) {
      const hasChildren = node.children.length > 0
      if (keyword && !matches(node)) {
        continue
      }

      rows.push({
        mod: node.mod,
        depth,
        hasChildren,
        selectedCount: hasChildren ? countSelected(node) : 0,
      })
      if (hasChildren && (keyword || bundlePicker.value?.expanded[node.mod.id])) {
        walk(node.children, depth + 1)
      }
    }
  }

  walk(bundleTree.value.top, 0)
  return rows
})

function toggleGroup(modId: string) {
  if (!bundlePicker.value) {
    return
  }

  bundlePicker.value.expanded = {
    ...bundlePicker.value.expanded,
    [modId]: !bundlePicker.value.expanded[modId],
  }
}

function clickRow(row: PickerRow) {
  if (row.hasChildren || row.mod.isDummy) {
    toggleGroup(row.mod.id)
    return
  }

  if (row.depth > 0) {
    selectBundleChild(row.mod)
    return
  }

  toggleBundleMember(row.mod.id)
}

function allGroupIds(): string[] {
  const ids: string[] = []
  const walk = (nodes: PickerNode[]) => {
    for (const node of nodes) {
      if (node.children.length > 0) {
        ids.push(node.mod.id)
        walk(node.children)
      }
    }
  }
  walk(bundleTree.value.top)
  return ids
}

function toggleAllGroups() {
  if (!bundlePicker.value) {
    return
  }

  const ids = allGroupIds()
  const anyExpanded = ids.some((id) => bundlePicker.value?.expanded[id])
  bundlePicker.value.expanded = Object.fromEntries(ids.map((id) => [id, !anyExpanded]))
}

/** Nexus 更新检查结果（只在用户点「检查更新」后填充）。 */
const updates = ref<Record<string, ModUpdateInfo>>({})
const checkingUpdates = ref(false)
const updateSummary = ref<string | null>(null)

const updateCount = computed(
  () => Object.values(updates.value).filter((item) => item.hasUpdate).length,
)

/** 宿主拦截 WebView2 的打开/下载，把真实路径转成这个事件；页面负责导入。 */
function onFilesDropped(event: Event) {
  const paths = (event as CustomEvent<{ paths?: string[] }>).detail?.paths ?? []
  void (async () => {
    for (const path of paths) {
      await importDroppedPath(path)
    }
  })()
}

/** 目录先探测是不是 Fluffy 游戏目录；是就走目录导入，否则按原来的单来源导入。 */
async function importDroppedPath(path: string) {
  try {
    const probe = await rpc.call<{ isLibrary: boolean }>('fluffy.scanLibrary', { path })
    if (probe.isLibrary) {
      await importFluffyLibrary(path)
      return
    }
  } catch {
    // 不是目录/不是 Fluffy 布局：走普通导入。
  }

  await importSourcePath(path)
}

async function load(recognize = false) {
  if (!props.gameKey) {
    mods.value = []
    return
  }

  loading.value = true
  error.value = null
  try {
    if (recognize) {
      job.value = {
        label: '识别 Mods 包',
        operation: 'mods.recognize',
        stage: '扫描',
        current: null,
        total: null,
      }
      const result = await runJob<{
        scanned: number
        imported: number
        removed: number
        failed: string[]
      }>('mods.recognize', { gameKey: props.gameKey }, (progress) => {
        job.value = { ...progress, label: '识别 Mods 包' }
      })

      if (result.imported > 0) {
        updateSummary.value = `已识别 ${result.imported} 个包`
      } else if (result.removed > 0) {
        updateSummary.value = `已清理 ${result.removed} 个失效条目`
      }

      if (result.failed.length > 0) {
        error.value = `部分包识别失败：${result.failed.slice(0, 3).join('；')}`
      }
    }

    mods.value = await rpc.call<StagedMod[]>('mods.list', { gameKey: props.gameKey })
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    job.value = null
    loading.value = false
  }
}

void load(true)

type ModRow =
  | { kind: 'mod'; key: string; mod: StagedMod }
  | { kind: 'bundle'; key: string; name: string; members: StagedMod[] }

/** 同一 bundleId 的多个变体在库里只显示一行；启用时再弹窗选变体。 */
const rows = computed<ModRow[]>(() => {
  const bundles = new Map<string, StagedMod[]>()
  const result: ModRow[] = []

  for (const mod of mods.value) {
    if (mod.bundleId) {
      const members = bundles.get(mod.bundleId) ?? []
      members.push(mod)
      bundles.set(mod.bundleId, members)
    } else {
      result.push({ kind: 'mod', key: mod.id, mod })
    }
  }

  for (const [bundleId, members] of bundles) {
    if (members.length === 1) {
      result.push({ kind: 'mod', key: members[0].id, mod: members[0] })
    } else {
      result.push({
        kind: 'bundle',
        key: bundleId,
        name: members[0].bundleName ?? members[0].name,
        members,
      })
    }
  }

  return result
})

function rowMembers(row: ModRow) {
  return row.kind === 'mod' ? [row.mod] : row.members
}

function rowEnabled(row: ModRow) {
  return rowMembers(row).some((mod) => mod.enabled)
}

function rowEnabledMembers(row: ModRow) {
  return rowMembers(row).filter((mod) => mod.enabled)
}

function previewCandidates(row: ModRow) {
  if (row.kind === 'mod') {
    return [row.mod.id]
  }

  const enabled = rowEnabledMembers(row)
  const rest = row.members.filter((mod) => !mod.isDummy && !enabled.includes(mod))
  return [...enabled, ...rest].map((mod) => mod.id)
}

function clampPreviewPosition(x: number, y: number) {
  let left = x + PREVIEW_GAP
  if (left + PREVIEW_SIZE > window.innerWidth - PREVIEW_MARGIN) {
    left = x - PREVIEW_SIZE - PREVIEW_GAP
  }
  left = Math.max(PREVIEW_MARGIN, Math.min(left, window.innerWidth - PREVIEW_SIZE - PREVIEW_MARGIN))

  let top = y + PREVIEW_GAP
  if (top + PREVIEW_SIZE > window.innerHeight - PREVIEW_MARGIN) {
    top = window.innerHeight - PREVIEW_SIZE - PREVIEW_MARGIN
  }
  top = Math.max(PREVIEW_MARGIN, top)
  return { x: left, y: top }
}

function startHoverPreview(event: MouseEvent, row: ModRow) {
  previewHoverKey = row.key
  previewHoverX = event.clientX
  previewHoverY = event.clientY
  if (previewHoverTimer !== null) {
    window.clearTimeout(previewHoverTimer)
  }
  hoverPreview.value = null

  const key = row.key
  previewHoverTimer = window.setTimeout(() => {
    previewHoverTimer = null
    void showHoverPreview(key, row)
  }, 350)
}

function moveHoverPreview(event: MouseEvent) {
  previewHoverX = event.clientX
  previewHoverY = event.clientY
  if (hoverPreview.value) {
    const position = clampPreviewPosition(previewHoverX, previewHoverY)
    hoverPreview.value = { ...hoverPreview.value, ...position }
  }
}

function clearHoverPreview() {
  previewHoverKey = null
  if (previewHoverTimer !== null) {
    window.clearTimeout(previewHoverTimer)
    previewHoverTimer = null
  }
  hoverPreview.value = null
}

async function resolvePreview(row: ModRow) {
  if (!props.gameKey) return null

  for (const modId of previewCandidates(row)) {
    if (previewCache.has(modId)) {
      const cached = previewCache.get(modId)
      if (cached) return cached
      continue
    }

    try {
      const result = await rpc.call<{ preview?: string | null }>('mods.preview', {
        gameKey: props.gameKey,
        modId,
      })
      const preview = result.preview ?? null
      previewCache.set(modId, preview)
      if (preview) return preview
    } catch {
      previewCache.set(modId, null)
    }
  }
  return null
}

async function showHoverPreview(key: string, row: ModRow) {
  const src = await resolvePreview(row)
  if (!src || previewHoverKey !== key) return
  const position = clampPreviewPosition(previewHoverX, previewHoverY)
  hoverPreview.value = { src, ...position }
}

function rowName(row: ModRow) {
  return row.kind === 'mod' ? row.mod.name : row.name
}

function rowBytes(row: ModRow) {
  const seenPackages = new Set<string>()
  let total = 0
  for (const mod of rowMembers(row)) {
    // Fluffy 多个变体共用一个压缩包，合集行只算一次；展示实际占用的包大小，
    // 而不是把所有变体的文件清单长度相加（会重复计算共享文件）。
    if (mod.packagePath) {
      const key = mod.packagePath.toLowerCase()
      if (seenPackages.has(key)) continue
      seenPackages.add(key)
    }
    total += modBytes(mod)
  }
  return total
}

function rowFileCount(row: ModRow) {
  return rowMembers(row).reduce((sum, mod) => sum + mod.files.length, 0)
}

function rowVersion(row: ModRow) {
  if (row.kind === 'bundle') {
    const bundleVersion = row.members.find((mod) => mod.bundleVersion)?.bundleVersion
    if (bundleVersion) return bundleVersion
  }

  const enabled = rowEnabledMembers(row)
  if (enabled.length === 1) return displayVersion(enabled[0])
  if (enabled.length > 1) return `${enabled.length} 个选项`
  return row.kind === 'mod' ? displayVersion(row.mod) : null
}

/** 合集行也显示更新提示：优先看已启用的变体，否则看任意变体。 */
function rowUpdate(row: ModRow) {
  if (row.kind === 'mod') {
    return updates.value[row.mod.id] ?? null
  }

  const enabled = rowEnabledMembers(row)
  const candidates = enabled.length > 0 ? enabled : row.members
  return candidates.map((mod) => updates.value[mod.id]).find((update) => update?.hasUpdate) ?? null
}

function rowSubtitle(row: ModRow) {
  if (row.kind === 'mod') {
    return row.mod.bundleId
      ? `合集 ${row.mod.bundleName} · ${resourceName(row.mod)}`
      : resourceName(row.mod)
  }

  const enabled = rowEnabledMembers(row)
  const optionCount = row.members.filter((mod) => !mod.isDummy).length
  const picked = enabled.length > 0
    ? `已启用 ${enabled.map((mod) => mod.variantName ?? mod.name).join('、')}`
    : '未选择选项'
  return `${optionCount} 个选项 · ${picked}`
}

function rowMatches(row: ModRow, keyword: string) {
  return rowMembers(row).some((mod) =>
    mod.name.toLowerCase().includes(keyword) ||
    resourceName(mod).toLowerCase().includes(keyword) ||
    mod.id.toLowerCase().includes(keyword),
  ) || rowName(row).toLowerCase().includes(keyword)
}

const visibleRows = computed(() => {
  const keyword = filter.value.trim().toLowerCase()
  const list = keyword ? rows.value.filter((row) => rowMatches(row, keyword)) : [...rows.value]

  return list.sort((a, b) => rowName(a).localeCompare(rowName(b)))
})

const entryCount = computed(() => rows.value.length)
const enabledCount = computed(() => rows.value.filter((row) => rowEnabled(row)).length)
const totalBytes = computed(() => rows.value.reduce((sum, row) => sum + rowBytes(row), 0))

/** 大小以实际占用的压缩包为准；目录来源才用服务端 totalBytes。 */
function modBytes(mod: StagedMod) {
  if (mod.packageBytes != null) return mod.packageBytes
  return mod.totalBytes ?? mod.files.reduce((sum, file) => sum + file.size, 0)
}

/** 白色标题是用户可改的显示名；灰色一行显示来源资源名（Nexus 标题或压缩包名）。 */
function resourceName(mod: StagedMod) {
  if (mod.nexus?.name) return mod.nexus.name
  const fileName = mod.sourcePath.split(/[\\/]/).filter(Boolean).pop() ?? ''
  return fileName || mod.id
}

/** 版本以 modinfo/Nexus 文件版本为准；两边都没有才显示 —。 */
function displayVersion(mod: StagedMod) {
  return mod.version ?? mod.nexus?.version ?? null
}

function notifyChanged() {
  window.dispatchEvent(new CustomEvent('rrm:changed', { detail: { gameKey: props.gameKey } }))
}

function openModFolder(mod: StagedMod) {
  void rpc.call('shell.openModFiles', { gameKey: props.gameKey, modId: mod.id })
}

function rowEditKey(row: ModRow) {
  return row.kind === 'mod' ? `mod:${row.mod.id}` : `bundle:${row.key}`
}

function startRenameRow(row: ModRow) {
  editingId.value = rowEditKey(row)
  editingName.value = rowName(row)
  void nextTick(() => {
    const input = document.getElementById('rrm-rename-input') as HTMLInputElement | null
    input?.focus()
    input?.select()
  })
}

function cancelRename() {
  editingId.value = null
}

async function commitRenameRow(row: ModRow) {
  if (editingId.value !== rowEditKey(row)) return

  const name = editingName.value.trim()
  editingId.value = null
  if (!name || name === rowName(row)) return

  try {
    if (row.kind === 'mod') {
      await rpc.call<{ id: string; name: string }>('mods.rename', { gameKey: props.gameKey, modId: row.mod.id, name })
    } else {
      await rpc.call('mods.renameBundle', { gameKey: props.gameKey, bundleId: row.key, name })
    }
    await load()
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
  }
}

async function toggleRow(row: ModRow) {
  if (row.kind === 'mod') {
    await toggle(row.mod)
    return
  }

  // 合集开关始终打开选项窗口：已启用时也用它调整/全部停用。
  openBundlePicker(row.members[0])
}

async function toggle(mod: StagedMod) {
  if (mod.enabled) {
    // 停用不弹窗：只关掉当前这个变体。
    await setEnabled(mod, false)
    return
  }

  const members = bundleMembers(mod)
  if (members.length > 1) {
    openBundlePicker(mod)
    return
  }

  await setEnabled(mod, true)
}

function bundleMembers(mod: StagedMod) {
  return mod.bundleId
    ? mods.value.filter((item) => item.bundleId === mod.bundleId)
    : [mod]
}

async function setEnabled(mod: StagedMod, enabled: boolean) {
  error.value = null

  try {
    await rpc.call('mods.enable', { gameKey: props.gameKey, modId: mod.id, enabled })
    await load()
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
    return
  }

  // 开关本身就是"应用"：不再要求用户额外点一次部署。
  await applyChanges(enabled ? `启用 ${mod.name}` : `停用 ${mod.name}`)
}

/** 一次改多个变体的启用状态，再统一部署一次。 */
async function setManyEnabled(members: StagedMod[], selectedIds: string[], label: string) {
  error.value = null

  try {
    for (const member of members) {
      await rpc.call('mods.enable', {
        gameKey: props.gameKey,
        modId: member.id,
        enabled: selectedIds.includes(member.id),
      })
    }
    await load()
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
    return
  }

  await applyChanges(label)
}

function openBundlePicker(mod: StagedMod) {
  const members = bundleMembers(mod)
  const hovered = members.find((member) => !member.isDummy) ?? members[0] ?? null
  bundleFilter.value = ''
  translation.value = null
  translateError.value = ''
  batchNote.value = ''
  batchConfirmOpen.value = false
  if (batchTranslating.value) {
    batchCancelRequested.value = true
  }
  translationLookupSeq++
  bundlePicker.value = {
    bundleName: mod.bundleName ?? mod.name,
    members,
    selected: members
      .filter((member) => member.enabled && !member.isDummy)
      .map((member) => member.id),
    previews: {},
    hovered,
    expanded: {},
  }

  if (hovered) {
    void loadCachedTranslation(hovered)
  }

  for (const member of members) {
    void loadPreview(member.id)
  }
}

async function loadPreview(modId: string) {
  try {
    const result = await rpc.call<{ preview?: string | null }>('mods.preview', {
      gameKey: props.gameKey,
      modId,
    })
    if (bundlePicker.value && result.preview) {
      bundlePicker.value.previews[modId] = result.preview
    }
  } catch {
    // 预览图缺失不影响选择。
  }
}

function toggleBundleMember(modId: string) {
  if (!bundlePicker.value) {
    return
  }

  const selected = bundlePicker.value.selected
  bundlePicker.value.selected = selected.includes(modId)
    ? selected.filter((item) => item !== modId)
    : [...selected, modId]
}

/** 二级分组里的选项是单选：选中一个，清掉同组其它选项。 */
function selectBundleChild(mod: StagedMod) {
  if (!bundlePicker.value) {
    return
  }

  const group = (mod.addonFor ?? '').trim().toLowerCase()
  const siblings = bundlePicker.value.members
    .filter((member) => !member.isDummy && (member.addonFor ?? '').trim().toLowerCase() === group)
    .map((member) => member.id)

  bundlePicker.value.selected = [
    ...bundlePicker.value.selected.filter((id) => !siblings.includes(id)),
    mod.id,
  ]
}

async function confirmBundleSelection() {
  if (!bundlePicker.value) {
    return
  }

  const picker = bundlePicker.value
  bundlePicker.value = null
  await setManyEnabled(picker.members, picker.selected, `应用 ${picker.bundleName} 的选项`)
}

/** 合集里全部停用（包括已启用的选项）。 */
async function disableBundle() {
  if (!bundlePicker.value) {
    return
  }

  const picker = bundlePicker.value
  bundlePicker.value = null
  await setManyEnabled(picker.members, [], `停用 ${picker.bundleName}`)
}

async function applyChanges(label: string) {
  await runWithProgress<{ written: number; removed: number; restored: number }>(
    label,
    'deploy.run',
    { gameKey: props.gameKey },
  )
}

async function runWithProgress<T>(label: string, method: string, params: Record<string, unknown>) {
  job.value = { label, operation: method, stage: '准备', current: null, total: null }
  error.value = null

  try {
    const result = await runJob<T>(method, params, (progress) => {
      job.value = { ...progress, label }
    })
    notifyChanged()
    await load()
    return result
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
    return null
  } finally {
    job.value = null
  }
}

async function importFromFile() {
  const path = await rpc.call<string | null>('file.pickArchive')
  if (path) {
    await importSourcePath(path)
  }
}

async function importFromFolder() {
  const path = await rpc.call<string | null>('file.pickFolder')
  if (path) {
    await importFluffyLibrary(path)
  }
}

async function importFluffyLibrary(path: string) {
  error.value = null
  updateSummary.value = null
  try {
    const result = await runWithProgress<{
      imported: number
      skipped: string[]
      failed: string[]
      warnings: string[]
    }>('导入 Fluffy 目录', 'fluffy.importLibrary', { gameKey: props.gameKey, path })

    if (!result) return

    const summary = [`已导入 ${result.imported} 个来源`]
    if (result.skipped.length > 0) summary.push(`跳过 ${result.skipped.length}`)
    if (result.failed.length > 0) summary.push(`失败 ${result.failed.length}`)
    if (result.warnings.length > 0) summary.push(result.warnings[0])
    updateSummary.value = summary.join(' · ')

    if (result.failed.length > 0) {
      error.value = `部分包导入失败：${result.failed.slice(0, 3).join('；')}`
    }
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
  }
}

async function openGameFolder() {
  if (!props.gameKey) return
  await rpc.call('shell.openGameFolder', { gameKey: props.gameKey })
}

function downloadReframework() {
  openExternal(reframeworkDownloadUrl)
}

async function installReframework() {
  if (!props.gameKey) return
  error.value = null
  try {
    await runWithProgress('安装 REFramework', 'prereq.installReframework', { gameKey: props.gameKey })
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
  }
}

async function installBepInEx() {
  if (!props.gameKey) return
  error.value = null
  try {
    await runWithProgress('安装 BepInEx', 'bepinex.install', { gameKey: props.gameKey })
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
  }
}

/** natives 类 mod 需要 REFramework 的松散文件加载；开启后要重启游戏才生效。 */
async function enableLooseFileLoader() {
  if (!props.gameKey) return
  error.value = null
  try {
    await rpc.call('prereq.enableLoose', { gameKey: props.gameKey })
    updateSummary.value = '已开启松散文件加载，重启游戏后生效'
    notifyChanged()
    await load()
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
  }
}

async function launchGame() {
  if (!props.gameKey) return
  error.value = null
  try {
    await rpc.call('shell.launchGame', { gameKey: props.gameKey })
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
  }
}

/**
 * 扫描 Fluffy 的 modinfo.ini：
 * - 0 个：普通 mod，沿用 mods.import；
 * - 有 modinfo：全部导入；多个变体共享 bundleId，启用时才弹窗让用户选。
 */
async function importSourcePath(path: string) {
  error.value = null
  try {
    // 扫描可能解包/读压缩包目录，放到后台任务，避免大包卡住界面。
    const scan = await runWithProgress<{ candidates: FluffyCandidate[] }>(
      '扫描压缩包',
      'fluffy.scan',
      { path },
    )

    if (!scan) {
      return
    }

    if (scan.candidates.length === 0) {
      await runWithProgress('导入', 'mods.import', { gameKey: props.gameKey, path })
      return
    }

    await importFluffy(path, scan.candidates.map((candidate) => candidate.key))
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
  }
}

async function importFluffy(path: string, keys: string[]) {
  await runWithProgress<{ imported: Array<{ name: string }> }>(
    '导入 Fluffy',
    'fluffy.import',
    { gameKey: props.gameKey, path, keys },
  )
}

/** 只比较版本号是否变化，不自动下载；真正更新仍走 Nexus/拖动压缩包。 */
async function checkUpdates() {
  checkingUpdates.value = true
  updateSummary.value = null

  try {
    const result = await runJob<{
      hasKey: boolean
      checkedCount: number
      updates: ModUpdateInfo[]
      message?: string | null
    }>('mods.checkUpdates', { gameKey: props.gameKey })

    updates.value = Object.fromEntries(result.updates.map((item) => [item.modId, item]))

    if (!result.hasKey) {
      updateSummary.value = result.message ?? '还没有保存 Nexus API key'
    } else if (result.checkedCount === 0) {
      updateSummary.value = '没有 Nexus 来源的 mod 可检查'
    } else {
      const count = result.updates.filter((item) => item.hasUpdate).length
      updateSummary.value = count === 0
        ? `已检查 ${result.checkedCount} 个 mod，全部是最新版本`
        : `发现 ${count} 个 mod 有新版本（版本列显示 → 新版本）`
    }
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    checkingUpdates.value = false
  }
}

async function purge() {
  askConfirm(
    '卸载全部 mod',
    '确定卸载该游戏的全部受管文件？被覆盖的原始文件会从备份还原。',
    '卸载',
    true,
    () => runWithProgress('卸载', 'purge.run', { gameKey: props.gameKey }),
  )
}

function askConfirm(
  title: string,
  message: string,
  confirmLabel: string,
  danger: boolean,
  action: () => Promise<void>,
) {
  confirmDialog.value = { title, message, confirmLabel, danger, action }
}

async function runConfirmed() {
  const dialog = confirmDialog.value
  confirmDialog.value = null
  if (dialog) {
    await dialog.action()
  }
}

function openMenu(event: MouseEvent, row: ModRow) {
  // 先按菜单尺寸夹住坐标，避免贴近窗口右下角时被裁掉。
  // 合集始终提供资源页：有 Nexus 来源就开原页，没有就按合集名在 Nexus 搜索。
  const hasNexus = row.kind === 'bundle'
    ? true
    : Boolean(row.mod.nexus)
  const width = 176
  const height = hasNexus ? 160 : 128
  menu.value = {
    x: Math.min(event.clientX, window.innerWidth - width - 8),
    y: Math.min(event.clientY, window.innerHeight - height - 8),
    row,
  }
}

function closeMenu() {
  menu.value = null
  importMenuOpen.value = false
}

function menuNexusMod() {
  if (!menu.value) return null
  return menu.value.row.kind === 'bundle'
    ? menu.value.row.members.find((member) => member.nexus) ?? null
    : menu.value.row.mod
}

/** 来源压缩包/目录名去掉扩展名；用于没有 Nexus 来源时按原始名搜索，而不是用户改的备注名。 */
function sourceStem(path: string | null | undefined) {
  if (!path) return ''
  const name = path.replace(/\\/g, '/').split('/').filter(Boolean).pop() ?? ''
  return name.replace(/\.(zip|7z|rar|tar|gz|tgz)$/i, '').trim()
}

function nexusSearchQuery(row: ModRow) {
  const members = rowMembers(row)
  const source = members.find((mod) => mod.sourcePath)?.sourcePath
    ?? members.find((mod) => mod.packagePath)?.packagePath
  return sourceStem(source) || rowName(row)
}

function menuOpenNexus() {
  if (!menu.value) return

  const mod = menuNexusMod()
  if (mod?.nexus) {
    void rpc.call('shell.openModPage', { gameKey: props.gameKey, modId: mod.id })
  } else if (menu.value.row.kind === 'bundle' && props.gameKey) {
    void rpc.call('shell.openNexusSearch', {
      gameKey: props.gameKey,
      query: nexusSearchQuery(menu.value.row),
    })
  }

  closeMenu()
}

function menuRename() {
  if (!menu.value) return
  const row = menu.value.row
  closeMenu()
  startRenameRow(row)
}

function openRowFolder(row: ModRow) {
  const member = rowEnabledMembers(row)[0] ?? rowMembers(row)[0]
  if (member) {
    openModFolder(member)
  }
}

function menuOpenFolder() {
  if (!menu.value) return
  openRowFolder(menu.value.row)
  closeMenu()
}

async function menuDelete() {
  if (!menu.value) return
  const row = menu.value.row
  closeMenu()

  const isBundle = row.kind === 'bundle'
  const label = isBundle ? `合集「${row.name}」（${row.members.length} 个变体）` : `「${rowName(row)}」`
  askConfirm(
    isBundle ? '删除合集' : '删除 mod',
    `确定从 mod 库删除${label}？仍在游戏中启用时会被拒绝，请先停用。`,
    isBundle ? '删除合集' : '删除 mod',
    true,
    async () => {
      try {
        if (isBundle) {
          await rpc.call('mods.deleteBundle', { gameKey: props.gameKey, bundleId: row.key })
        } else {
          await rpc.call('mods.delete', { gameKey: props.gameKey, modId: row.mod.id })
        }
        await load()
        notifyChanged()
      } catch (caught) {
        error.value = caught instanceof Error ? caught.message : String(caught)
      }
    },
  )
}

function onKeydown(event: KeyboardEvent) {
  if (event.key === 'Escape') {
    if (confirmDialog.value) {
      confirmDialog.value = null
    } else if (bundlePicker.value) {
      bundlePicker.value = null
    } else {
      closeMenu()
    }
    return
  }

  if (event.key === 'Enter' && bundlePicker.value && !isTyping(event.target)) {
    event.preventDefault()
    void confirmBundleSelection()
  }
}

function isTyping(target: EventTarget | null) {
  const element = target as HTMLElement | null
  return Boolean(
    element &&
      (element.tagName === 'INPUT' ||
        element.tagName === 'TEXTAREA' ||
        element.tagName === 'SELECT' ||
        element.isContentEditable),
  )
}

async function refreshGameRunning() {
  if (!props.gameKey) {
    gameRunning.value = false
    return
  }

  try {
    const result = await rpc.call<{ running: boolean }>('game.running', { gameKey: props.gameKey })
    gameRunning.value = result.running
  } catch {
    // 检测失败不阻塞 mod 操作；真正的写入口仍会在后端强制复查。
  }
}

onMounted(() => {
  window.addEventListener('click', closeMenu)
  window.addEventListener('keydown', onKeydown)
  window.addEventListener('scroll', closeMenu, true)
  window.addEventListener('scroll', clearHoverPreview, true)
  window.addEventListener('rrm:drop', onFilesDropped)
  void refreshGameRunning()
  gameRunningTimer = window.setInterval(refreshGameRunning, 2000)
})

onBeforeUnmount(() => {
  clearHoverPreview()
  window.removeEventListener('click', closeMenu)
  window.removeEventListener('keydown', onKeydown)
  window.removeEventListener('scroll', closeMenu, true)
  window.removeEventListener('scroll', clearHoverPreview, true)
  window.removeEventListener('rrm:drop', onFilesDropped)
  if (gameRunningTimer !== null) {
    window.clearInterval(gameRunningTimer)
    gameRunningTimer = null
  }
})

const progressText = computed(() => {
  if (!job.value) return ''
  const counter = job.value.total ? ` ${job.value.current}/${job.value.total}` : ''
  return `${job.value.stage}${counter}${job.value.message ? ' · ' + job.value.message : ''}`
})

const progressFraction = computed(() => {
  const current = job.value?.current
  const total = job.value?.total
  return current && total ? Math.min(1, current / total) : null
})
</script>

<template>
  <section class="relative flex h-full flex-col" @contextmenu.prevent="closeMenu">
    <header class="flex shrink-0 items-center gap-3 border-b border-border/70 px-6 py-3">
      <div class="min-w-0">
        <h1 class="text-base font-semibold">mod 库</h1>
        <p class="truncate text-xs text-muted-foreground">
          {{ entryCount }} 个 mod · 启用 {{ enabledCount }} · {{ formatSize(totalBytes) }} · 开关即应用，冲突会阻塞
        </p>
      </div>

      <div class="ml-auto flex items-center gap-1.5">
        <div class="relative">
          <button
            class="toolbar-button"
            :disabled="!gameKey"
            @click.stop="importMenuOpen = !importMenuOpen"
          >
            <FileArchive class="size-3.5" /> 导入压缩包
            <ChevronDown class="size-3" />
          </button>
          <div
            v-if="importMenuOpen"
            class="absolute right-0 top-full z-30 mt-1 w-48 overflow-hidden rounded-md border border-border bg-card py-1 text-xs shadow-2xl"
            @click.stop
          >
            <button
              class="menu-item"
              @click="importMenuOpen = false; importFromFile()"
            >
              <FileArchive class="size-3.5" /> 导入压缩包
            </button>
            <button
              class="menu-item"
              @click="importMenuOpen = false; importFromFolder()"
            >
              <FolderOpen class="size-3.5" /> 导入 Fluffy 目录
            </button>
          </div>
        </div>
        <button class="toolbar-button" :disabled="!gameKey" @click="openGameFolder">
          <FolderOpen class="size-3.5" /> 游戏目录
        </button>
        <button class="toolbar-button" :disabled="!gameKey || checkingUpdates" @click="checkUpdates">
          <RefreshCw class="size-3.5" :class="checkingUpdates ? 'animate-spin' : ''" />
          {{ checkingUpdates ? '检查中…' : '检查更新' }}
        </button>
        <button class="toolbar-button" :disabled="!gameKey || gameRunning" @click="purge">
          <RotateCcw class="size-3.5" /> 卸载
        </button>
        <button class="toolbar-button" :disabled="!gameKey" @click="load(true)">
          <RefreshCw class="size-3.5" />
        </button>
        <button class="toolbar-button primary" :disabled="!gameKey" @click="launchGame">
          <Play class="size-3.5" /> 启动游戏
        </button>
      </div>
    </header>

    <div
      v-if="gameRunning"
      class="flex shrink-0 items-start gap-2 border-b border-primary/40 bg-primary/10 px-6 py-2 text-xs text-primary"
    >
      <AlertTriangle class="mt-0.5 size-4 shrink-0" />
      <div class="min-w-0 flex-1">
        <span class="font-medium">游戏正在运行</span>
        —— 请先关闭游戏，再启用/禁用 mod、部署或卸载，避免写入被游戏占用或状态不一致。
      </div>
    </div>

    <div
      v-if="bepinexMissing"
      class="flex shrink-0 items-start gap-2 border-b border-warning/40 bg-warning/10 px-6 py-2 text-xs text-warning"
    >
      <AlertTriangle class="mt-0.5 size-4 shrink-0" />
      <div class="min-w-0 flex-1">
        <span class="font-medium">缺少 BepInEx</span>
        —— Unity 游戏的所有插件都需要 BepInEx 5 才能加载。
        <button
          class="ml-1 font-medium underline underline-offset-2 hover:no-underline disabled:opacity-40"
          :disabled="!!job || gameRunning"
          @click="installBepInEx"
        >
          为本游戏安装
        </button>
      </div>
    </div>

    <div
      v-if="reframeworkMissing"
      class="flex shrink-0 items-start gap-2 border-b border-warning/40 bg-warning/10 px-6 py-2 text-xs text-warning"
    >
      <AlertTriangle class="mt-0.5 size-4 shrink-0" />
      <div class="min-w-0 flex-1">
        <span class="font-medium">缺少 REFramework</span>
        —— 它是许多 mod 的<strong>必要前置</strong>，未安装时游戏不会加载松散文件或 pak_mods。
        <button
          class="ml-1 font-medium underline underline-offset-2 hover:no-underline disabled:opacity-40"
          :disabled="!!job || gameRunning"
          @click="installReframework"
        >
          为本游戏安装
        </button>
        <span class="mx-1 text-muted-foreground">/</span>
        <button class="font-medium underline underline-offset-2 hover:no-underline" @click="downloadReframework">
          打开下载页
        </button>
        <div v-if="gameDirectory" class="mt-0.5 break-all text-[11px] text-muted-foreground">
          检查路径：{{ gameDirectory }}
        </div>
      </div>
    </div>

    <div
      v-else-if="reframeworkChannelStale"
      class="flex shrink-0 items-start gap-2 border-b border-warning/40 bg-warning/10 px-6 py-2 text-xs text-warning"
    >
      <AlertTriangle class="mt-0.5 size-4 shrink-0" />
      <div class="min-w-0 flex-1">
        <span class="font-medium">REFramework 版本不适用于当前游戏</span>
        —— SF6 需要 nightly 构建；stable 1.5.9.1 已无法注入当前版本。
        <button
          class="ml-1 font-medium underline underline-offset-2 hover:no-underline disabled:opacity-40"
          :disabled="!!job || gameRunning"
          @click="installReframework"
        >
          更新到 nightly
        </button>
      </div>
    </div>

    <div
      v-else-if="looseFileLoaderDisabled"
      class="flex shrink-0 items-start gap-2 border-b border-warning/40 bg-warning/10 px-6 py-2 text-xs text-warning"
    >
      <AlertTriangle class="mt-0.5 size-4 shrink-0" />
      <div class="min-w-0 flex-1">
        <span class="font-medium">松散文件加载未开启</span>
        —— REFramework 已安装，但 <code>natives</code> 类 mod 需要开启 LooseFileLoader 才会被读取。
        <button
          class="ml-1 font-medium underline underline-offset-2 hover:no-underline disabled:opacity-40"
          :disabled="gameRunning"
          @click="enableLooseFileLoader"
        >
          开启（先关闭游戏，再重新启动）
        </button>
      </div>
    </div>

    <div v-if="job" class="border-b border-border/70 bg-accent/20 px-6 py-2" data-rrm-job-progress>
      <div class="flex items-center gap-2 text-xs text-muted-foreground">
        <span class="shrink-0 font-medium text-foreground">{{ job.label }}</span>
        <span class="min-w-0 flex-1 truncate">{{ progressText }}</span>
      </div>
      <Progress
        class="mt-1.5"
        :value="progressFraction === null ? 35 : progressFraction * 100"
      />
    </div>

    <div v-if="error" class="border-b border-destructive/40 bg-destructive/10 px-6 py-2 text-xs text-destructive">
      {{ error }}
    </div>

    <div class="flex items-center gap-2 border-b border-border/70 px-6 py-2">
      <input
        v-model="filter"
        placeholder="筛选名称或资源名…"
        class="w-64 rounded-md border border-border bg-background px-3 py-1.5 text-xs outline-none focus:ring-1 focus:ring-ring"
      />
      <span class="text-[11px] text-muted-foreground">
        打开开关即写入游戏
      </span>
      <span
        v-if="updateSummary"
        class="ml-auto text-[11px]"
        :class="updateCount > 0 ? 'text-primary' : 'text-muted-foreground'"
      >
        {{ updateSummary }}
      </span>
    </div>

    <div v-if="loading" class="flex-1 px-6 py-4">
      <div v-for="index in 5" :key="index" class="flex animate-pulse items-center gap-4 border-b border-border/40 py-3">
        <div class="h-5 w-9 rounded-full bg-muted" />
        <div class="h-4 flex-1 rounded bg-muted" />
        <div class="h-4 w-16 rounded bg-muted" />
        <div class="h-4 w-10 rounded bg-muted" />
        <div class="h-4 w-14 rounded bg-muted" />
        <div class="size-6 rounded bg-muted" />
      </div>
    </div>
    <div v-else-if="visibleRows.length === 0" class="px-6 py-10 text-sm text-muted-foreground">
      还没有导入 mod。用「导入压缩包」，或把压缩包/目录拖进窗口。
    </div>

    <div v-else class="flex-1 overflow-auto">
      <table class="w-full table-fixed border-collapse text-sm">
        <colgroup>
          <col class="w-[88px]" />
          <col />
          <col class="w-[100px]" />
          <col class="w-[64px]" />
          <col class="w-[96px]" />
          <col class="w-[56px]" />
        </colgroup>
        <thead class="sticky top-0 bg-card text-left text-xs text-muted-foreground">
          <tr>
            <th class="whitespace-nowrap px-6 py-2 font-medium">启用</th>
            <th class="px-3 py-2 font-medium">名称</th>
            <th class="px-3 py-2 font-medium">版本</th>
            <th class="px-3 py-2 font-medium">文件</th>
            <th class="px-3 py-2 font-medium">大小</th>
            <th class="w-12 px-3 py-2 font-medium"></th>
          </tr>
        </thead>
        <tbody>
          <tr
            v-for="row in visibleRows"
            :key="row.key"
            class="border-t border-border/60 hover:bg-accent/40"
            :class="rowEnabled(row) ? '' : 'opacity-70'"
            @contextmenu.prevent.stop="openMenu($event, row)"
            @mouseenter="startHoverPreview($event, row)"
            @mousemove="moveHoverPreview"
            @mouseleave="clearHoverPreview"
          >
            <td class="px-6 py-2">
              <button
                type="button"
                role="switch"
                :aria-checked="rowEnabled(row) ? 'true' : 'false'"
                :disabled="job !== null || gameRunning"
                class="relative inline-flex h-5 w-9 items-center rounded-full transition-colors disabled:cursor-not-allowed disabled:opacity-50"
                :class="rowEnabled(row) ? 'bg-primary' : 'bg-border'"
                :title="row.kind === 'bundle'
                  ? (rowEnabled(row) ? '已启用，关闭会停用全部变体' : '打开后选择要启用的变体')
                  : (rowEnabled(row) ? '已启用，关闭即从游戏移除' : '未启用，打开即写入游戏')"
                @click="toggleRow(row)"
              >
                <span
                  class="inline-block size-4 rounded-full bg-white shadow transition-transform"
                  :class="rowEnabled(row) ? 'translate-x-[18px]' : 'translate-x-0.5'"
                />
              </button>
            </td>
            <td class="px-3 py-2">
              <input
                v-if="editingId === rowEditKey(row)"
                id="rrm-rename-input"
                v-model="editingName"
                class="w-full max-w-56 rounded border border-ring bg-background px-2 py-0.5 text-sm font-medium outline-none"
                maxlength="120"
                @keydown.enter.prevent="commitRenameRow(row)"
                @keydown.esc.prevent="cancelRename"
                @blur="commitRenameRow(row)"
              />
              <div
                v-else
                class="flex min-w-0 cursor-text items-center gap-1 font-medium"
                :title="rowName(row)"
                @dblclick="startRenameRow(row)"
              >
                <span class="min-w-0 truncate">{{ rowName(row) }}</span>
                <span
                  v-if="row.kind === 'bundle'"
                  class="shrink-0 rounded bg-primary/15 px-1 py-0.5 text-[11px] font-normal text-primary"
                >
                  合集
                </span>
              </div>
              <div class="truncate text-[11px] text-muted-foreground" :title="rowSubtitle(row)">
                {{ rowSubtitle(row) }}
              </div>
            </td>
            <td class="truncate px-3 py-2 text-muted-foreground">
              <span>{{ rowVersion(row) ?? '—' }}</span>
              <span
                v-if="rowUpdate(row)"
                class="ml-1 text-primary"
                :title="`Nexus 最新版本 ${rowUpdate(row)?.latest}`"
              >
                → {{ rowUpdate(row)?.latest }}
              </span>
            </td>
            <td class="px-3 py-2 text-muted-foreground">{{ rowFileCount(row) }}</td>
            <td class="px-3 py-2 text-muted-foreground">{{ formatSize(rowBytes(row)) }}</td>
            <td class="px-3 py-2 text-right">
              <button
                class="icon-button"
                title="更多操作"
                @click.stop="openMenu($event, row)"
              >
                <MoreHorizontal class="size-4" />
              </button>
            </td>
          </tr>
        </tbody>
      </table>
    </div>

    <!-- mod 行右键菜单：只提供资源页/重命名/文件夹，不再弹浏览器默认菜单 -->
    <div
      v-if="menu"
      class="fixed z-50 w-44 overflow-hidden rounded-md border border-border bg-card py-1 text-xs shadow-2xl"
      :style="{ left: `${menu.x}px`, top: `${menu.y}px` }"
      @click.stop
    >
      <button v-if="menu.row.kind === 'bundle' || menuNexusMod()?.nexus" class="menu-item" @click="menuOpenNexus">
        <ExternalLink class="size-3.5" /> 打开资源网页
      </button>
      <button class="menu-item" @click="menuRename">
        <Pencil class="size-3.5" /> 重命名
      </button>
      <button class="menu-item" @click="menuOpenFolder">
        <FolderOpen class="size-3.5" /> 打开文件夹
      </button>
      <button class="menu-item text-destructive" @click="menuDelete">
        <Trash2 class="size-3.5" /> {{ menu.row.kind === 'bundle' ? '删除合集' : '删除 mod' }}
      </button>
    </div>

    <!-- Fluffy 合集：启用变体时弹窗选择；悬停右侧看预览与说明 -->
    <div
      v-if="bundlePicker"
      class="absolute inset-0 z-40 flex items-center justify-center bg-black/60 p-6"
      @click.self="bundlePicker = null"
    >
      <div class="flex h-[80vh] max-h-[760px] w-full max-w-[760px] flex-col overflow-hidden rounded-xl border border-border bg-card shadow-2xl">
        <div class="flex items-center gap-2 border-b border-border px-5 py-3">
          <h2 class="text-sm font-semibold">选择要启用的选项</h2>
          <span class="truncate text-xs text-muted-foreground">{{ bundleTree.title || bundlePicker.bundleName }}</span>
          <button class="icon-button ml-auto" @click="bundlePicker = null"><X class="size-4" /></button>
        </div>

        <div class="flex min-h-0 flex-1">
          <div class="w-[58%] shrink-0 overflow-auto border-r border-border p-3">
            <div class="mb-2 flex flex-wrap items-center justify-between gap-1.5 px-1">
              <span class="min-w-0 text-[11px] text-muted-foreground">
                树形选项；组内单选，组内有已选项时左侧显示 −，悬停看右侧预览与说明。
              </span>
              <div class="ml-auto flex shrink-0 items-center gap-1.5">
                <button
                  v-if="batchTranslating"
                  class="rounded border border-warning/50 px-2 py-0.5 text-[11px] text-warning hover:bg-warning/10"
                  @click="batchCancelRequested = true"
                >
                  {{ batchCancelRequested ? '正在停止…' : `停止翻译 ${batchDone}/${batchTotal}` }}
                </button>
                <button
                  v-else
                  class="rounded border border-primary/40 bg-primary/5 px-2 py-0.5 text-[11px] text-primary hover:bg-primary/10 disabled:opacity-40"
                  :disabled="batchCandidateCount === 0"
                  :title="batchCandidateCount === 0 ? '当前没有可翻译的备注' : '翻译当前合集所有选项的备注'"
                  @click="requestBatchTranslation"
                >
                  翻译全部备注
                </button>
                <button class="rounded border border-border px-2 py-0.5 text-[11px] hover:bg-accent" @click="toggleAllGroups">
                  全部展开/收起
                </button>
              </div>
            </div>

            <p v-if="batchNote" class="mb-2 px-1 text-[11px]" :class="batchFailed > 0 ? 'text-warning' : 'text-muted-foreground'">
              {{ batchNote }}
            </p>

            <input
              v-model="bundleFilter"
              placeholder="筛选选项…"
              class="mb-2 w-full rounded-md border border-border bg-background px-2.5 py-1.5 text-xs outline-none focus:ring-1 focus:ring-ring"
            />

            <div
              v-for="row in bundleRows"
              :key="row.mod.id"
              class="tree-row flex cursor-pointer items-center gap-2 rounded-md py-1.5 pr-2 transition-colors focus:bg-accent focus:outline-none"
              :class="bundlePicker.hovered?.id === row.mod.id ? 'bg-accent' : 'hover:bg-accent/50'"
              :style="{ paddingLeft: `${8 + row.depth * 20}px` }"
              tabindex="0"
              @mouseenter="hoverBundleRow(row.mod)"
              @click="clickRow(row)"
              @keydown.space.prevent.stop="clickRow(row)"
            >
              <button
                v-if="row.hasChildren"
                class="tree-toggle"
                :title="bundlePicker.expanded[row.mod.id] ? '收起' : '展开'"
                @click.stop="toggleGroup(row.mod.id)"
              >
                <component :is="bundlePicker.expanded[row.mod.id] ? Minus : Plus" class="size-3" />
              </button>
              <span v-else class="size-4 shrink-0" />

              <span
                v-if="row.hasChildren || row.mod.isDummy"
                class="flex size-4 shrink-0 items-center justify-center rounded-sm border"
                :class="
                  row.selectedCount > 0
                    ? 'border-primary bg-primary/25 text-primary'
                    : 'border-border bg-muted'
                "
                :title="row.selectedCount > 0 ? '组内有已选项' : undefined"
                :aria-label="row.selectedCount > 0 ? '组内有已选项' : undefined"
              >
                <Minus v-if="row.selectedCount > 0" class="size-3" />
              </span>
              <input
                v-else
                class="tree-check shrink-0"
                :type="row.depth > 0 ? 'radio' : 'checkbox'"
                :name="row.depth > 0 ? `bundle-group-${row.mod.addonFor ?? row.depth}` : undefined"
                :checked="bundlePicker.selected.includes(row.mod.id)"
                :disabled="gameRunning"
                @click.stop
                @change="row.depth > 0 ? selectBundleChild(row.mod) : toggleBundleMember(row.mod.id)"
              />

              <span
                class="min-w-0 flex-1 truncate text-sm"
                :class="row.hasChildren || row.mod.isDummy ? 'font-medium' : ''"
              >
                <span
                  v-if="row.hasChildren && groupPrefix(row.mod)"
                  class="mr-1 rounded bg-muted px-1 py-0.5 font-mono text-[11px] text-muted-foreground"
                >
                  {{ groupPrefix(row.mod) }}
                </span>
                {{ variantLabel(row.mod) }}
              </span>
              <span v-if="displayVersion(row.mod)" class="shrink-0 text-[11px] text-muted-foreground">
                v{{ displayVersion(row.mod) }}
              </span>
            </div>

            <div v-if="bundleRows.length === 0" class="px-2 py-6 text-xs text-muted-foreground">
              {{ bundleTree.top.length === 0 ? '这个合集没有可选择的选项。' : '没有匹配的选项。' }}
            </div>
          </div>

          <div class="flex min-w-0 flex-1 flex-col overflow-auto p-4">
            <template v-if="bundlePicker.hovered">
              <div
                class="mb-3 flex h-64 w-full shrink-0 items-center justify-center overflow-hidden rounded-md border border-border bg-muted/20"
              >
                <img
                  v-if="bundlePicker.previews[bundlePicker.hovered.id]"
                  :src="bundlePicker.previews[bundlePicker.hovered.id]"
                  alt=""
                  class="h-full w-full object-contain"
                />
                <span v-else class="text-xs text-muted-foreground">没有预览图</span>
              </div>

              <div class="flex items-start gap-2">
                <div class="line-clamp-2 min-w-0 flex-1 break-words text-sm font-semibold" :title="hoveredTitle">
                  {{ hoveredTitle }}
                </div>
                <button
                  v-if="hoveredTranslatable && !hoveredTranslationActive"
                  class="toolbar-button h-6 shrink-0 px-2 text-[11px]"
                  :disabled="translating || batchTranslating"
                  @click="startTranslation"
                >
                  {{ translating ? '翻译中…' : '翻译' }}
                </button>
                <button
                  v-else-if="hoveredTranslationActive && !translation?.awaitingConfirm"
                  class="toolbar-button h-6 shrink-0 px-2 text-[11px]"
                  @click="toggleTranslationOriginal"
                >
                  {{ translation?.showOriginal ? '译文' : '原文' }}
                </button>
              </div>
              <div class="mt-0.5 text-xs text-muted-foreground">
                <span v-if="displayVersion(bundlePicker.hovered)">v{{ displayVersion(bundlePicker.hovered) }} · </span>
                {{ bundlePicker.hovered.files.length }} 文件 · {{ formatSize(modBytes(bundlePicker.hovered)) }}
              </div>
              <p
                class="mt-3 line-clamp-[8] whitespace-pre-wrap break-words text-xs leading-relaxed text-muted-foreground"
                :title="hoveredDescription"
              >
                {{ hoveredDescription }}
              </p>
              <div
                v-if="translation?.awaitingConfirm && translation.modId === bundlePicker.hovered.id"
                class="mt-3 rounded-md border border-border bg-muted/30 p-2 text-[11px] text-muted-foreground"
              >
                <p>标题和描述会通过 MyMemory 发送到在线翻译服务，只发送这两段文本。</p>
                <div class="mt-2 flex items-center gap-2">
                  <button class="toolbar-button" @click="translation = null">取消</button>
                  <button class="toolbar-button primary" :disabled="translating" @click="confirmTranslation">
                    {{ translating ? '翻译中…' : '继续翻译' }}
                  </button>
                </div>
              </div>
              <p v-if="translateError" class="mt-2 text-[11px] text-destructive">{{ translateError }}</p>
            </template>
          </div>
        </div>

        <div class="flex items-center justify-between border-t border-border px-5 py-3">
          <span class="text-[11px] text-muted-foreground">已选 {{ bundlePicker.selected.length }} 个</span>
          <div class="flex items-center gap-2">
            <button class="toolbar-button" :disabled="gameRunning" @click="disableBundle">全部停用</button>
            <button class="toolbar-button" @click="bundlePicker = null">取消</button>
            <button class="toolbar-button primary" :disabled="gameRunning" @click="confirmBundleSelection">
              应用选择
            </button>
          </div>
        </div>
      </div>
    </div>

    <div
      v-if="hoverPreview"
      class="pointer-events-none fixed z-50 flex size-60 items-center justify-center overflow-hidden rounded-xl border border-border bg-card p-2 shadow-2xl"
      :style="{ left: `${hoverPreview.x}px`, top: `${hoverPreview.y}px` }"
    >
      <img :src="hoverPreview.src" alt="" class="h-full w-full object-contain" />
    </div>

    <ConfirmDialog
      v-if="batchConfirmOpen"
      title="翻译全部备注"
      :message="batchConfirmMessage"
      confirm-label="开始翻译"
      @cancel="batchConfirmOpen = false"
      @confirm="confirmBatchTranslation"
    />

    <ConfirmDialog
      v-if="confirmDialog"
      :title="confirmDialog.title"
      :message="confirmDialog.message"
      :confirm-label="confirmDialog.confirmLabel"
      :danger="confirmDialog.danger"
      @cancel="confirmDialog = null"
      @confirm="runConfirmed"
    />

  </section>
</template>

<style scoped>
.toolbar-button {
  display: inline-flex;
  align-items: center;
  gap: 0.35rem;
  border: 1px solid var(--border);
  border-radius: 0.375rem;
  padding: 0.3rem 0.55rem;
  font-size: 0.75rem;
  line-height: 1.1;
  white-space: nowrap;
  color: var(--foreground);
  background: transparent;
  transition: background-color 120ms ease;
}

.toolbar-button:hover:not(:disabled) {
  background: var(--accent);
}

.toolbar-button:disabled {
  opacity: 0.4;
  cursor: not-allowed;
}

.toolbar-button.primary {
  border-color: transparent;
  background: var(--primary);
  color: var(--primary-foreground);
}

.toolbar-button.primary:hover:not(:disabled) {
  filter: brightness(1.08);
}

.toolbar-button.danger {
  border-color: transparent;
  background: var(--destructive);
  color: white;
}

.toolbar-button.danger:hover:not(:disabled) {
  filter: brightness(1.08);
}

.icon-button {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 1.5rem;
  height: 1.5rem;
  border-radius: 0.25rem;
  color: var(--muted-foreground);
}

.icon-button:hover {
  background: var(--accent);
  color: var(--foreground);
}

.menu-item {
  display: flex;
  align-items: center;
  gap: 0.5rem;
  width: 100%;
  padding: 0.4rem 0.65rem;
  text-align: left;
  color: var(--foreground);
}

.menu-item:hover {
  background: var(--accent);
}

.tree-toggle {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 1rem;
  height: 1rem;
  flex-shrink: 0;
  border: 1px solid var(--border);
  border-radius: 0.25rem;
  background: var(--muted);
  color: var(--muted-foreground);
}

.tree-toggle:hover {
  background: var(--accent);
  color: var(--foreground);
}

.tree-check {
  appearance: none;
  -webkit-appearance: none;
  width: 1rem;
  height: 1rem;
  border: 1px solid var(--border);
  border-radius: 0.2rem;
  background: transparent;
}

.tree-check:checked {
  border-color: var(--primary);
  background: var(--primary);
}
</style>
