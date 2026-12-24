<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import {
  AlertTriangle,
  ExternalLink,
  FileArchive,
  FolderOpen,
  Image as ImageIcon,
  Minus,
  MoreHorizontal,
  Pencil,
  Play,
  Plus,
  RefreshCw,
  RotateCcw,
  Shirt,
  Trash2,
  ChevronDown,
} from '@lucide/vue'
import { openExternal, rpc } from '../rpc'
import { runJob, type JobProgress } from '../jobs'
import { formatBytes as formatSize } from '../format'
import type {
  FluffyCandidate,
  OutfitSlotView,
  SlotInspectionResult,
  SlotInstallResult,
  SlotUninstallResult,
  SlotsLoaderInstallResult,
  SlotsStatusReport,
  StagedMod,
} from '../types'
import Progress from '../components/ui/Progress.vue'
import ConfirmDialog from '../components/ui/ConfirmDialog.vue'

const props = defineProps<{
  gameKey: string | null
  presetId?: string | null
  reframeworkMissing?: boolean
  looseFileLoaderDisabled?: boolean
  bepinexMissing?: boolean
  gameDirectory?: string
}>()

const reframeworkDownloadUrl = 'https://github.com/praydog/REFramework/releases/latest'

const mods = ref<StagedMod[]>([])
const loading = ref(false)
const error = ref<string | null>(null)
const filter = ref('')
const characterFilter = ref('')
const characterMenuOpen = ref(false)
const notice = ref<string | null>(null)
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

/** 当前选中的列表行（mod:<id> 或 bundle:<bundleId>）；默认不选中。 */
const selectedRowKey = ref<string | null>(null)

const isSf6 = computed(() => props.presetId === 'sf6' || props.gameKey === 'sf6')

interface ModConflictGroup {
  path: string
  modIds: string[]
}

interface RowConflict {
  path: string
  others: Array<{ rowKey: string; name: string; enabled: boolean; slot: boolean; active: boolean }>
}

/** 全库同目标路径重叠（由后端按目标映射计算；同合集内部不算冲突）。 */
const conflictGroups = ref<ModConflictGroup[]>([])

/** SF6 Slots Loader 状态与 RRM 管理的额外服装槽位。 */
const slotsReport = ref<SlotsStatusReport | null>(null)
const slotsModalOpen = ref(false)
const slotDialog = ref<{
  sourceKind: 'mod' | 'bundle'
  sourceId: string
  sourceModIds: string[]
  sourceName: string
  inspection: SlotInspectionResult
  outfitName: string
  character: string
  busy: boolean
  error: string | null
} | null>(null)

/** 当前详情项的预览 URL（只保留一项；图片由本地虚拟主机直读，不再把 base64 图片过桥）。 */
const previews = ref<Record<string, string>>({})

/** Fluffy 合集：选中合集行时在中间栏编辑选项（selected=已勾选，hovered=详情展示项）。 */
const bundlePicker = ref<{
  bundleName: string
  members: StagedMod[]
  selected: string[]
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
    title: (mod.variantName?.trim() || mod.name || '').trim(),
    description: (mod.description ?? '').trim(),
  }
}

const hoveredSourceText = computed(() => {
  const mod = detailMod.value
  return mod ? sourceTextFor(mod) : { title: '', description: '' }
})

const hoveredTranslationActive = computed(() => {
  const mod = detailMod.value
  return !!mod && translation.value?.modId === mod.id
})

const hoveredTitle = computed(() => {
  const mod = detailMod.value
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

function setBundleHovered(mod: StagedMod | null) {
  const changed = bundlePicker.value?.hovered?.id !== mod?.id
  if (bundlePicker.value) {
    bundlePicker.value.hovered = mod
  }

  translateError.value = ''
  if (changed) {
    translation.value = null
    if (mod) {
      void loadCachedTranslation(mod)
      void loadPreview(mod.id)
    }
  }
}

function hoverBundleRow(mod: StagedMod) {
  setBundleHovered(mod)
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
        detailMod.value?.id !== mod.id ||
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
  const mod = detailMod.value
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
  const mod = detailMod.value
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
    // 请求期间可能已切到别的选项/mod，结果只回填给发起时的 mod。
    if (detailMod.value?.id !== mod.id) return
    translation.value = {
      modId: mod.id,
      title: title.text || source.title,
      description: description.text || source.description,
      showOriginal: false,
      awaitingConfirm: false,
    }
  } catch (caught) {
    if (detailMod.value?.id !== mod.id) return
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
  return (mod.variantName?.trim() || mod.name).trim()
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

// 筛选后若当前悬停项被过滤掉，自动切到第一条可见的非 Dummy 选项；没有可见项时显示空态占位。
watch(bundleFilter, () => {
  const picker = bundlePicker.value
  if (!picker) {
    return
  }

  const rows = bundleRows.value
  if (picker.hovered && rows.some((row) => row.mod.id === picker.hovered?.id)) {
    return
  }

  setBundleHovered(rows.find((row) => !row.mod.isDummy)?.mod ?? null)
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
        notice.value = `已识别 ${result.imported} 个包`
      } else if (result.removed > 0) {
        notice.value = `已清理 ${result.removed} 个失效条目`
      }

      if (result.failed.length > 0) {
        error.value = `部分包识别失败：${result.failed.slice(0, 3).join('；')}`
      }
    }

    mods.value = await rpc.call<StagedMod[]>('mods.list', { gameKey: props.gameKey })
    syncSelectionAfterLoad()
    await loadConflicts()
    if (isSf6.value) {
      await loadSlotsStatus()
    }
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

/** 同一 bundleId 的多个变体在库里只显示一行；选中后在中间栏编辑选项。 */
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

const UNKNOWN_CHARACTER = '未知角色'
const UNKNOWN_CHARACTER_KEY = '__unknown__'
const UNKNOWN_SLOT = '未知插槽'

function characterName(category?: string | null) {
  if (!category) return ''
  const parts = category.split('>').map((part) => part.trim()).filter(Boolean)
  const last = parts[parts.length - 1]
  return last && !last.startsWith('!') ? last : ''
}

/** SF6 优先用后端按文件路径 esfNNN 推断的角色（Slotsloader 语义），无法识别时才回退 modinfo.category。 */
function modCharacterNames(mod: StagedMod): string[] {
  if (isSf6.value && mod.characters && mod.characters.length > 0) {
    return mod.characters
  }
  const fallback = characterName(mod.category)
  return fallback ? [fallback] : []
}

function rowCharacterNames(row: ModRow): string[] {
  const names = new Map<string, string>()
  for (const mod of rowMembers(row)) {
    for (const name of modCharacterNames(mod)) {
      const key = name.toLowerCase()
      if (!names.has(key)) names.set(key, name)
    }
  }
  return [...names.values()]
}

const SLOT_C_PATTERN = /(?:^|[^A-Za-z0-9])C(\d+)(?![0-9])/i
// outfit 开头的命名（如 Outfit01、Outfit 02）也视为插槽；前导零去掉后映射为 C+数字。
const SLOT_OUTFIT_PATTERN = /(?:^|[^A-Za-z0-9])outfit[\s_-]*(\d+)(?![0-9])/i

function slotFromText(text?: string | null) {
  if (!text) return ''
  const cMatch = text.match(SLOT_C_PATTERN)
  if (cMatch) return `C${cMatch[1]}`
  const outfitMatch = text.match(SLOT_OUTFIT_PATTERN)
  if (!outfitMatch) return ''
  return `C${outfitMatch[1].replace(/^0+(?=\d)/, '')}`
}

function sourceBaseName(path?: string | null) {
  return (path ?? '').split(/[\\/]/).filter(Boolean).pop() ?? ''
}

function modSlot(mod: StagedMod) {
  for (const text of [mod.variantName, mod.name, mod.addonFor]) {
    const slot = slotFromText(text)
    if (slot) return slot
  }
  return slotFromText(sourceBaseName(mod.packagePath ?? mod.sourcePath))
}

function archiveFormat(mod: StagedMod) {
  const packageName = sourceBaseName(mod.packagePath)
  const sourceName = sourceBaseName(mod.sourcePath)
  const name = packageName || sourceName
  if (!mod.packagePath && !/\.(zip|7z|rar|tar|gz|tgz|bz2|xz|lz)$/i.test(name)) {
    return '文件夹'
  }
  const match = name.match(/\.([^.]+)$/)
  return match ? match[1].toUpperCase() : '文件夹'
}

function distinctValues(values: string[]) {
  return [...new Set(values.filter((value) => value.length > 0))]
}

function rowSlotLabel(row: ModRow) {
  const slots = distinctValues(rowMembers(row).map(modSlot))
  return slots.length === 0 ? UNKNOWN_SLOT : slots.length === 1 ? slots[0] : '多插槽'
}

function rowFormatLabel(row: ModRow) {
  const formats = distinctValues(rowMembers(row).map(archiveFormat))
  return formats.length === 0 ? '文件夹' : formats.length === 1 ? formats[0] : '多格式'
}

function rowVersionLabel(row: ModRow) {
  const members = rowMembers(row).filter((mod) => !mod.isDummy)
  const version = row.kind === 'bundle'
    ? members.find((mod) => (mod.bundleVersion ?? '').trim())?.bundleVersion
      ?? members.find((mod) => (mod.version ?? '').trim())?.version
    : row.mod.version
  const trimmed = (version ?? '').trim()
  if (!trimmed) return '版本未知'
  return /^v/i.test(trimmed) ? trimmed : `v${trimmed}`
}

function rowImportedLabel(row: ModRow) {
  const times = rowMembers(row)
    .map((mod) => Date.parse(mod.installedAt))
    .filter((value) => Number.isFinite(value))
  if (times.length === 0) return '时间未知'
  const date = new Date(Math.max(...times))
  const pad = (value: number) => String(value).padStart(2, '0')
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())} ${pad(date.getHours())}:${pad(date.getMinutes())}`
}

interface RowDisplay {
  characters: string[]
  subtitle: string
  details: string
  version: string
  imported: string
}

const EMPTY_ROW_DISPLAY: RowDisplay = {
  characters: [],
  subtitle: '',
  details: '',
  version: '',
  imported: '',
}

/**
 * 列表展示字段只在 mod 库变化时计算一次：进度条刷新会驱动模板重渲染，
 * 不能每次都重新扫描文件路径或格式化日期。
 */
const rowDisplayMap = computed(() => {
  const map = new Map<string, RowDisplay>()
  for (const row of rows.value) {
    const characters = rowCharacterNames(row)
    const characterLabel = characters.length === 0
      ? UNKNOWN_CHARACTER
      : characters.length === 1 ? characters[0] : '多角色'
    const slot = rowSlotLabel(row)
    const format = rowFormatLabel(row)
    const size = formatSize(rowBytes(row))
    map.set(row.key, {
      characters,
      details: `${slot} · ${format} · ${size}`,
      subtitle: `${characterLabel} - ${slot} - ${format} - ${size}`,
      version: rowVersionLabel(row),
      imported: rowImportedLabel(row),
    })
  }
  return map
})

function rowDisplay(row: ModRow) {
  return rowDisplayMap.value.get(row.key) ?? EMPTY_ROW_DISPLAY
}

function rowMatches(row: ModRow, keyword: string) {
  return rowMembers(row).some((mod) =>
    mod.name.toLowerCase().includes(keyword) ||
    resourceName(mod).toLowerCase().includes(keyword) ||
    mod.id.toLowerCase().includes(keyword),
  ) || rowName(row).toLowerCase().includes(keyword) ||
    rowDisplay(row).subtitle.toLowerCase().includes(keyword)
}

const characterOptions = computed(() => {
  const roles = new Map<string, { label: string; count: number }>()
  let unknown = 0
  for (const row of rows.value) {
    const names = rowCharacterNames(row)
    if (names.length === 0) {
      unknown++
      continue
    }

    const seen = new Set<string>()
    for (const name of names) {
      const key = name.toLowerCase()
      if (seen.has(key)) continue
      seen.add(key)
      const existing = roles.get(key)
      if (existing) {
        existing.count++
      } else {
        roles.set(key, { label: name, count: 1 })
      }
    }
  }

  return {
    all: rows.value.length,
    unknown,
    roles: [...roles.entries()]
      .map(([value, info]) => ({ value, label: info.label, count: info.count }))
      .sort((a, b) => a.label.localeCompare(b.label, undefined, { numeric: true, sensitivity: 'base' })),
  }
})

const characterFilterLabel = computed(() => {
  const value = characterFilter.value
  if (!value) return `角色：全部 (${characterOptions.value.all})`
  if (value === UNKNOWN_CHARACTER_KEY) {
    return `角色：${UNKNOWN_CHARACTER} (${characterOptions.value.unknown})`
  }
  const option = characterOptions.value.roles.find((item) => item.value === value)
  return option ? `角色：${option.label} (${option.count})` : '角色：全部'
})

function rowMatchesCharacter(row: ModRow, selected: string) {
  if (!selected) return true
  const names = rowCharacterNames(row)
  if (selected === UNKNOWN_CHARACTER_KEY) return names.length === 0
  return names.some((name) => name.toLowerCase() === selected)
}

function selectCharacter(value: string) {
  characterFilter.value = value
  characterMenuOpen.value = false
}

const visibleRows = computed(() => {
  const keyword = filter.value.trim().toLowerCase()
  const character = characterFilter.value
  const list = rows.value.filter(
    (row) => (!keyword || rowMatches(row, keyword)) && rowMatchesCharacter(row, character),
  )

  return list.sort((a, b) => rowName(a).localeCompare(rowName(b)))
})

watch(characterOptions, (options) => {
  const value = characterFilter.value
  if (!value) return
  if (value === UNKNOWN_CHARACTER_KEY) {
    if (options.unknown === 0) characterFilter.value = ''
    return
  }
  if (!options.roles.some((option) => option.value === value)) {
    characterFilter.value = ''
  }
})

const selectedRow = computed<ModRow | null>(() => {
  const key = selectedRowKey.value
  return key ? rows.value.find((row) => row.key === key) ?? null : null
})

const selectedMod = computed(() => (selectedRow.value?.kind === 'mod' ? selectedRow.value.mod : null))
const selectedModOptionLabel = computed(() => {
  const mod = selectedMod.value
  return mod ? (mod.variantName?.trim() || mod.name) : ''
})
const detailMod = computed(() => bundlePicker.value?.hovered ?? selectedMod.value)
const detailPreview = computed(() => {
  const mod = detailMod.value
  return mod ? previews.value[mod.id] ?? null : null
})

watch(
  () => detailMod.value?.id ?? '',
  (id) => {
    // 只释放与当前详情项无关的旧预览；异步返回的旧请求结果不会再写入缓存。
    if (Object.keys(previews.value).some((key) => key !== id)) {
      previews.value = {}
    }
  },
)
const canInstallSelected = computed(() => {
  const row = selectedRow.value
  if (!row) return false
  return row.kind === 'mod' || (bundlePicker.value?.selected.length ?? 0) > 0
})
const canUninstallSelected = computed(() => {
  const row = selectedRow.value
  return !!row && rowEnabled(row)
})

/** 安装/卸载互斥：已安装且（合集）当前勾选与已启用集合一致时显示卸载，否则显示安装。 */
const showUninstallAction = computed(() => {
  const row = selectedRow.value
  if (!row) {
    return false
  }

  if (row.kind === 'mod') {
    return row.mod.enabled
  }

  const picker = bundlePicker.value
  if (!picker) {
    return false
  }

  const enabledIds = new Set(
    picker.members.filter((member) => member.enabled && !member.isDummy).map((member) => member.id),
  )
  if (enabledIds.size === 0) {
    return false
  }

  const selectedIds = new Set(picker.selected)
  if (selectedIds.size === 0) {
    return true
  }

  if (enabledIds.size !== selectedIds.size) {
    return false
  }

  return [...enabledIds].every((id) => selectedIds.has(id))
})

const selectionBusy = computed(() => job.value !== null || gameRunning.value)

interface SlotSource {
  sourceKind: 'mod' | 'bundle'
  sourceId: string
  sourceModIds: string[]
  sourceName: string
}

let lastConflictSignature = ''

/** 启用/禁用不改变 mod 文件集合；库成员与文件摘要不变时无需重复计算冲突。 */
function conflictSignature() {
  return mods.value
    .map((mod) => `${mod.id}:${mod.fileCount ?? mod.files?.length ?? 0}:${mod.totalBytes ?? 0}`)
    .sort()
    .join('|')
}

async function loadConflicts() {
  if (!props.gameKey) {
    conflictGroups.value = []
    lastConflictSignature = ''
    return
  }

  const signature = conflictSignature()
  if (signature === lastConflictSignature) {
    return
  }

  try {
    conflictGroups.value = await rpc.call<ModConflictGroup[]>('mods.conflicts', { gameKey: props.gameKey })
    lastConflictSignature = signature
  } catch {
    conflictGroups.value = []
    lastConflictSignature = ''
  }
}

const slotsBySource = computed(() => {
  const map = new Map<string, OutfitSlotView[]>()
  for (const slot of slotsReport.value?.slots ?? []) {
    const key = slot.sourceId.toLowerCase()
    const list = map.get(key) ?? []
    list.push(slot)
    map.set(key, list)
  }
  return map
})

function rowSlots(row: ModRow) {
  const sourceId = row.kind === 'mod' ? row.mod.id : row.key
  return slotsBySource.value.get(sourceId.toLowerCase()) ?? []
}

/** 存在 RRM 管理的槽位即视为槽位安装（含待重启/不在上次结果/文件被修改）。 */
function rowHasSlotInstall(row: ModRow) {
  return rowSlots(row).length > 0
}

/** 列表活动状态：普通「替换安装」或「槽位安装」任一存在即高亮并计入已启用。 */
function rowActive(row: ModRow) {
  return rowEnabled(row) || rowHasSlotInstall(row)
}

function installModeLabel(enabled: boolean, slot: boolean) {
  if (enabled && slot) return '替换安装 + 槽位安装'
  if (enabled) return '替换安装'
  if (slot) return '槽位安装'
  return '未启用'
}

const rowConflictMap = computed(() => {
  const map = new Map<string, RowConflict[]>()
  type ConflictRow = { rowKey: string; name: string; enabled: boolean; slot: boolean; active: boolean }
  const modLookup = new Map<string, ConflictRow>()
  for (const row of rows.value) {
    const enabled = rowEnabled(row)
    const slot = rowHasSlotInstall(row)
    const info: ConflictRow = { rowKey: row.key, name: rowName(row), enabled, slot, active: enabled || slot }
    for (const mod of rowMembers(row)) {
      modLookup.set(mod.id, info)
    }
  }

  for (const group of conflictGroups.value) {
    const rowsInGroup = new Map<string, ConflictRow>()
    for (const modId of group.modIds) {
      const info = modLookup.get(modId)
      if (info && !rowsInGroup.has(info.rowKey)) {
        rowsInGroup.set(info.rowKey, info)
      }
    }
    if (rowsInGroup.size < 2) continue

    for (const info of rowsInGroup.values()) {
      const others = [...rowsInGroup.values()]
        .filter((other) => other.rowKey !== info.rowKey)
        .sort((a, b) => Number(b.active) - Number(a.active) || a.name.localeCompare(b.name))
      const list = map.get(info.rowKey) ?? []
      list.push({ path: group.path, others })
      map.set(info.rowKey, list)
    }
  }

  for (const list of map.values()) {
    list.sort((a, b) => {
      const aActive = a.others.some((other) => other.active) ? 1 : 0
      const bActive = b.others.some((other) => other.active) ? 1 : 0
      return bActive - aActive || a.path.localeCompare(b.path)
    })
  }
  return map
})

function rowConflicts(row: ModRow) {
  return rowConflictMap.value.get(row.key) ?? []
}

async function loadSlotsStatus() {
  if (!isSf6.value || !props.gameKey) {
    slotsReport.value = null
    return
  }

  try {
    slotsReport.value = await rpc.call<SlotsStatusReport>('slots.status', { gameKey: props.gameKey })
  } catch {
    slotsReport.value = null
  }
}

function orderedSelectedModIds() {
  const picker = bundlePicker.value
  if (!picker) return []
  const selected = new Set(picker.selected)
  const ids: string[] = []
  const visit = (nodes: PickerNode[]) => {
    for (const node of nodes) {
      if (!node.mod.isDummy && selected.has(node.mod.id)) {
        ids.push(node.mod.id)
      }
      visit(node.children)
    }
  }
  visit(bundleTree.value.top)
  return ids
}

function currentSlotSource(): SlotSource | null {
  const row = selectedRow.value
  if (!row || !isSf6.value) return null
  if (row.kind === 'mod') {
    return {
      sourceKind: 'mod',
      sourceId: row.mod.id,
      sourceModIds: [row.mod.id],
      sourceName: variantLabel(row.mod),
    }
  }

  const ids = orderedSelectedModIds()
  if (ids.length === 0) return null
  return {
    sourceKind: 'bundle',
    sourceId: row.key,
    sourceModIds: ids,
    sourceName: row.name,
  }
}

const selectedSlots = computed(() => {
  const row = selectedRow.value
  return row ? rowSlots(row) : []
})

const canInstallSlotSource = computed(() => currentSlotSource() !== null)

const slotDialogExisting = computed(() => {
  const dialog = slotDialog.value
  if (!dialog) return null
  const option = dialog.inspection.characters.find((item) => item.character === dialog.character)
  if (!option) return null
  const name = dialog.outfitName.trim().toLowerCase()
  if (!name) return null
  return slotsReport.value?.slots.find(
    (slot) =>
      slot.characterCode.toLowerCase() === option.characterCode.toLowerCase() &&
      slot.name.toLowerCase() === name,
  ) ?? null
})

function slotStateLabel(state: OutfitSlotView['state']) {
  switch (state) {
    case 'loaded':
      return '已加载'
    case 'pendingRestart':
      return '待重启生效'
    case 'notInLastResult':
      return '不在上次 loader 结果中'
    default:
      return '文件已修改/缺失'
  }
}

function slotStateClass(state: OutfitSlotView['state']) {
  switch (state) {
    case 'loaded':
      return 'text-primary'
    case 'pendingRestart':
      return 'text-warning'
    case 'notInLastResult':
      return 'text-muted-foreground'
    default:
      return 'text-destructive'
  }
}

async function openSlotDialog(source: SlotSource) {
  if (!props.gameKey) return
  error.value = null
  try {
    const inspection = await rpc.call<SlotInspectionResult>('slots.inspect', {
      gameKey: props.gameKey,
      sourceKind: source.sourceKind,
      sourceId: source.sourceId,
      sourceModIds: source.sourceModIds,
    })
    slotDialog.value = {
      ...source,
      inspection,
      outfitName: inspection.defaultName,
      character: inspection.characters.length === 1 ? inspection.characters[0].character : '',
      busy: false,
      error: null,
    }
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
  }
}

async function installLoaderForSlots(
  source: SlotSource,
  packagePath: string | null,
  allowOverwrite: boolean,
  installReframeworkFirst: boolean,
) {
  if (!props.gameKey || job.value) return
  error.value = null
  job.value = { label: '安装 SF6 Slots Loader', operation: 'slots.loader.install', stage: '准备', current: null, total: null }
  try {
    if (installReframeworkFirst) {
      await runJob<unknown>('prereq.installReframework', { gameKey: props.gameKey }, (progress) => {
        job.value = { ...progress, label: '安装 REFramework' }
      })
      notifyChanged()
      await loadSlotsStatus()
    }

    const result = await runJob<SlotsLoaderInstallResult>(
      'slots.loader.install',
      { gameKey: props.gameKey, packagePath: packagePath ?? null, allowOverwrite },
      (progress) => {
        job.value = { ...progress, label: '安装 SF6 Slots Loader' }
      },
    )
    if (result.needsConfirmation && result.conflicts.length > 0 && !result.installed) {
      job.value = null
      const list = result.conflicts.slice(0, 8).map((path) => `· ${path}`).join('\n')
      const more = result.conflicts.length > 8 ? `\n… 共 ${result.conflicts.length} 个文件` : ''
      askConfirm(
        '覆盖已有文件前确认',
        `以下已有文件不是由 RRM 管理或已被修改：\n${list}${more}\n\n确认后会先备份到 data/slots/loader/backups，再覆盖这些文件。`,
        '备份并覆盖',
        false,
        async () => {
          await installLoaderForSlots(source, packagePath, true, false)
        },
      )
      return
    }

    notice.value = `SF6 Slots Loader ${result.version ?? ''} 已安装`
    notifyChanged()
    await loadSlotsStatus()
    job.value = null
    await openSlotDialog(source)
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    if (job.value?.operation === 'slots.loader.install') {
      job.value = null
    }
  }
}

function promptLoaderForSlots(source: SlotSource) {
  const loader = slotsReport.value?.loader
  const needsReframework = !loader || !loader.reframeworkInstalled
  const message = needsReframework
    ? 'SF6 额外服装槽位需要 Slots Loader，而它需要先安装 REFramework。\n是否先安装 REFramework，再安装 SF6 Slots Loader？'
    : '安装 SF6 额外服装槽位需要先安装 SF6 Slots Loader。\n是否立即安装？'
  askConfirm('需要 SF6 Slots Loader', message, '安装并继续', false, async () => {
    await installLoaderForSlots(source, null, false, needsReframework)
  })
}

async function requestInstallSlot() {
  const source = currentSlotSource()
  if (!source || selectionBusy.value) return
  error.value = null
  await loadSlotsStatus()
  if (!slotsReport.value) {
    error.value = '无法读取 SF6 Slots Loader 状态，请稍后重试'
    return
  }
  if (!slotsReport.value.loader.installed) {
    promptLoaderForSlots(source)
    return
  }
  await openSlotDialog(source)
}

async function confirmSlotDialog() {
  const dialog = slotDialog.value
  if (!dialog || dialog.busy) return
  const outfitName = dialog.outfitName.trim()
  if (!dialog.character) {
    dialog.error = '请选择目标角色'
    return
  }
  if (!outfitName) {
    dialog.error = '槽位名称不能为空'
    return
  }
  dialog.error = null
  const existing = slotDialogExisting.value
  if (existing) {
    askConfirm(
      '更新已有槽位',
      `将用当前选项覆盖 RRM 管理的槽位「${dialog.character} / ${existing.name}」内的文件。`,
      '更新槽位',
      false,
      async () => {
        await performSlotInstall(true)
      },
    )
    return
  }
  await performSlotInstall(false)
}

async function performSlotInstall(replaceExisting: boolean) {
  const dialog = slotDialog.value
  if (!dialog || dialog.busy || !props.gameKey) return
  dialog.busy = true
  dialog.error = null
  error.value = null
  job.value = { label: '安装服装槽位', operation: 'slots.install', stage: '准备', current: null, total: null }
  try {
    const result = await runJob<SlotInstallResult>(
      'slots.install',
      {
        gameKey: props.gameKey,
        sourceKind: dialog.sourceKind,
        sourceId: dialog.sourceId,
        sourceModIds: dialog.sourceModIds,
        character: dialog.character,
        outfitName: dialog.outfitName.trim(),
        replaceExisting,
      },
      (progress) => {
        job.value = { ...progress, label: '安装服装槽位' }
      },
    )
    slotDialog.value = null
    notice.value = `已${result.updated ? '更新' : '安装'}槽位「${result.slot.name}」，重启游戏生效`
    notifyChanged()
    await load()
  } catch (caught) {
    const message = caught instanceof Error ? caught.message : String(caught)
    if (slotDialog.value) {
      slotDialog.value.error = message
      slotDialog.value.busy = false
    } else {
      error.value = message
    }
  } finally {
    if (slotDialog.value) slotDialog.value.busy = false
    if (job.value?.operation === 'slots.install') job.value = null
  }
}

async function openSlotsManager() {
  await loadSlotsStatus()
  slotsModalOpen.value = true
}

function uninstallSlot(slot: OutfitSlotView) {
  askConfirm(
    '卸载服装槽位',
    `将删除槽位目录 reframework/costume_mods/${slot.relativeSource}。\n不会影响普通 mod 或其它槽位；如目录内文件被外部修改，会拒绝删除。`,
    '卸载槽位',
    true,
    async () => {
      if (!props.gameKey) return
      try {
        error.value = null
        await rpc.call<SlotUninstallResult>('slots.uninstall', { gameKey: props.gameKey, slotId: slot.id })
        notice.value = `已卸载槽位「${slot.name}」，重启游戏生效`
        notifyChanged()
        await load()
      } catch (caught) {
        error.value = caught instanceof Error ? caught.message : String(caught)
        await loadSlotsStatus()
      }
    },
  )
}

watch(visibleRows, (rows) => {
  if (selectedRowKey.value && !rows.some((row) => row.key === selectedRowKey.value)) {
    resetSelection()
  }
})

const entryCount = computed(() => rows.value.length)
const enabledCount = computed(() => rows.value.filter((row) => rowActive(row)).length)
const totalBytes = computed(() => rows.value.reduce((sum, row) => sum + rowBytes(row), 0))

/** 大小以实际占用的压缩包为准；目录来源才用服务端 totalBytes。 */
function modBytes(mod: StagedMod) {
  if (mod.packageBytes != null) return mod.packageBytes
  return mod.totalBytes ?? mod.files?.reduce((sum, file) => sum + file.size, 0) ?? 0
}

/** 白色标题是用户可改的显示名；灰色一行显示来源资源名（Nexus 标题或压缩包名）。 */
function resourceName(mod: StagedMod) {
  if (mod.nexus?.name) return mod.nexus.name
  const fileName = mod.sourcePath.split(/[\\/]/).filter(Boolean).pop() ?? ''
  return fileName || mod.id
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

function resetSelection() {
  selectedRowKey.value = null
  bundlePicker.value = null
  translation.value = null
  translateError.value = ''
  batchNote.value = ''
  batchConfirmOpen.value = false
  if (batchTranslating.value) {
    batchCancelRequested.value = true
  }
  translationLookupSeq++
}

function selectRow(row: ModRow) {
  if (selectedRowKey.value === row.key) {
    return
  }

  resetSelection()
  selectedRowKey.value = row.key
  if (row.kind === 'bundle') {
    const hovered = row.members.find((member) => !member.isDummy) ?? null
    bundleFilter.value = ''
    bundlePicker.value = {
      bundleName: row.name,
      members: row.members,
      selected: row.members
        .filter((member) => member.enabled && !member.isDummy)
        .map((member) => member.id),
      hovered,
      expanded: {},
    }
    if (hovered) {
      void loadCachedTranslation(hovered)
      void loadPreview(hovered.id)
    }
    return
  }

  bundlePicker.value = null
  void loadPreview(row.mod.id)
  void loadCachedTranslation(row.mod)
}

/** 部署/重命名后刷新选中项的成员引用与默认文件；选中项被删或过滤掉时清空。 */
function syncSelectionAfterLoad() {
  const key = selectedRowKey.value
  if (!key) {
    return
  }

  const row = rows.value.find((item) => item.key === key)
  if (!row) {
    resetSelection()
    return
  }

  if (row.kind === 'bundle') {
    const picker = bundlePicker.value
    if (picker) {
      picker.members = row.members
      picker.bundleName = row.name
    }
    return
  }

  void loadPreview(row.mod.id)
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
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
    return
  }

  await applyChanges(enabled ? `安装 ${mod.name}` : `卸载 ${mod.name}`)
}

/** 一次改多个变体的启用状态，再统一部署一次。 */
async function setManyEnabled(members: StagedMod[], selectedIds: string[], label: string) {
  error.value = null
  const selected = new Set(selectedIds)
  const enable = members.filter((member) => selected.has(member.id)).map((member) => member.id)
  const disable = members.filter((member) => !selected.has(member.id)).map((member) => member.id)

  try {
    await rpc.call('mods.enableMany', {
      gameKey: props.gameKey,
      enable,
      disable,
    })
  } catch (caught) {
    error.value = caught instanceof Error ? caught.message : String(caught)
    return
  }

  await applyChanges(label)
}

const previewLoading = new Set<string>()
const previewMissing = new Set<string>()

/** 按需加载当前详情项预览 URL；只保留当前一项，切换 mod/悬停项时释放旧项。 */
async function loadPreview(modId: string) {
  if (previews.value[modId] || previewLoading.has(modId) || previewMissing.has(modId)) {
    return
  }
  previewLoading.add(modId)
  try {
    const result = await rpc.call<{ preview?: string | null }>('mods.preview', {
      gameKey: props.gameKey,
      modId,
    })
    if (result.preview) {
      if (detailMod.value?.id === modId) {
        previews.value = { [modId]: result.preview }
      }
    } else {
      previewMissing.add(modId)
    }
  } catch {
    // 预览图缺失/读取失败不影响选择；不永久记缺失，下次可重试。
  } finally {
    previewLoading.delete(modId)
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

/** 二级分组里的选项单选，但再次点击已选项可以取消（允许整组不选）。 */
function selectBundleChild(mod: StagedMod) {
  if (!bundlePicker.value) {
    return
  }

  const group = (mod.addonFor ?? '').trim().toLowerCase()
  const siblings = bundlePicker.value.members
    .filter((member) => !member.isDummy && (member.addonFor ?? '').trim().toLowerCase() === group)
    .map((member) => member.id)

  if (bundlePicker.value.selected.includes(mod.id)) {
    bundlePicker.value.selected = bundlePicker.value.selected.filter((id) => id !== mod.id)
    return
  }

  bundlePicker.value.selected = [
    ...bundlePicker.value.selected.filter((id) => !siblings.includes(id)),
    mod.id,
  ]
}

/** 详情栏底部「安装」：单 mod 启用整包，合集应用当前勾选集合。 */
async function installSelected() {
  const row = selectedRow.value
  if (!row || selectionBusy.value) {
    return
  }

  if (row.kind === 'bundle') {
    const picker = bundlePicker.value
    if (!picker || picker.selected.length === 0) {
      return
    }
    await setManyEnabled(picker.members, picker.selected, `安装 ${picker.bundleName} 的选项`)
    return
  }

  await setEnabled(row.mod, true)
}

/** 详情栏底部「卸载」：单 mod 卸载自身，合集卸载该合集全部已安装变体。 */
async function uninstallSelected() {
  const row = selectedRow.value
  if (!row || selectionBusy.value || !rowEnabled(row)) {
    return
  }

  if (row.kind === 'bundle') {
    const members = bundlePicker.value?.members ?? row.members
    await setManyEnabled(members, [], `卸载 ${row.name}`)
    return
  }

  await setEnabled(row.mod, false)
}

async function applyChanges(label: string) {
  const result = await runWithProgress<{ written: number; removed: number; restored: number }>(
    label,
    'deploy.run',
    { gameKey: props.gameKey },
  )
  if (!result) {
    // 部署失败（如冲突阻塞）时选择集合已变化：刷新列表但保留错误提示。
    const failure = error.value
    await load()
    error.value = failure
  }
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
  notice.value = null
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
    notice.value = summary.join(' · ')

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
    notice.value = '已开启松散文件加载，重启游戏后生效'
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
 * - 有 modinfo：全部导入；多个变体共享 bundleId，选中后在中间栏选择选项。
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

async function purge() {
  const message = isSf6.value
    ? '确定卸载该游戏的全部受管文件？被覆盖的原始文件会从备份还原；RRM 管理的服装槽位也会被卸载，被外部修改的槽位会保留并提示。'
    : '确定卸载该游戏的全部受管文件？被覆盖的原始文件会从备份还原。'
  askConfirm(
    '卸载全部 mod',
    message,
    '卸载全部',
    true,
    async () => {
      const result = await runWithProgress<{
        slotsRemoved?: string[]
        slotsPreserved?: string[]
        slotWarnings?: string[]
      }>('卸载全部', 'purge.run', { gameKey: props.gameKey })
      if (!result) return
      const removed = result.slotsRemoved?.length ?? 0
      const preserved = result.slotsPreserved?.length ?? 0
      if (preserved > 0) {
        const detail = result.slotWarnings?.length ? `：${result.slotWarnings[0]}` : ''
        notice.value = `已卸载全部；服装槽位卸载 ${removed} 个，保留 ${preserved} 个${detail}`
      } else if (removed > 0) {
        notice.value = `已卸载全部，含 ${removed} 个服装槽位`
      }
    },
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
  characterMenuOpen.value = false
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
    } else {
      closeMenu()
    }
    return
  }

  if (event.key === 'Enter' && selectedRow.value && !isTyping(event.target)) {
    event.preventDefault()
    void installSelected()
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
  window.addEventListener('rrm:drop', onFilesDropped)
  void refreshGameRunning()
  gameRunningTimer = window.setInterval(refreshGameRunning, 2000)
})

onBeforeUnmount(() => {
  window.removeEventListener('click', closeMenu)
  window.removeEventListener('keydown', onKeydown)
  window.removeEventListener('scroll', closeMenu, true)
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
    <header class="flex shrink-0 flex-wrap items-center gap-x-3 gap-y-2 border-b border-border/70 px-6 py-3">
      <div class="min-w-0">
        <h1 class="text-base font-semibold">MOD库</h1>
        <p class="truncate text-xs text-muted-foreground">
          {{ entryCount }} 个 mod · 已启用 {{ enabledCount }} · {{ formatSize(totalBytes) }} · 安装即应用，冲突会阻塞
        </p>
      </div>

      <div class="ml-auto flex flex-wrap items-center justify-end gap-1.5">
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
        <button v-if="isSf6" class="toolbar-button" :disabled="!gameKey" @click="openSlotsManager">
          <Shirt class="size-3.5" /> 服装槽位
          <span v-if="(slotsReport?.slots.length ?? 0) > 0" class="rounded bg-primary/15 px-1 text-[10px] text-primary">
            {{ slotsReport?.slots.length }}
          </span>
        </button>
        <button class="toolbar-button" :disabled="!gameKey || gameRunning" @click="purge">
          <RotateCcw class="size-3.5" /> 卸载全部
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

    <div v-if="error" class="shrink-0 break-words border-b border-destructive/40 bg-destructive/10 px-6 py-2 text-xs text-destructive">
      {{ error }}
    </div>

    <div class="flex shrink-0 flex-wrap items-center gap-x-2 gap-y-1.5 border-b border-border/70 px-6 py-2">
      <input
        v-model="filter"
        placeholder="筛选名称、角色或资源名…"
        class="w-full max-w-64 min-w-0 rounded-md border border-border bg-background px-3 py-1.5 text-xs outline-none focus:ring-1 focus:ring-ring sm:w-64"
      />
      <div class="relative min-w-0">
        <button
          class="flex w-full max-w-56 items-center gap-1.5 rounded-md border border-border bg-background px-3 py-1.5 text-xs hover:bg-accent sm:w-56"
          :title="characterFilterLabel"
          @click.stop="characterMenuOpen = !characterMenuOpen"
        >
          <span class="min-w-0 flex-1 truncate text-left">{{ characterFilterLabel }}</span>
          <ChevronDown class="size-3 shrink-0 text-muted-foreground" />
        </button>
        <div
          v-if="characterMenuOpen"
          class="absolute left-0 top-full z-30 mt-1 max-h-72 w-56 overflow-y-auto rounded-md border border-border bg-card py-1 text-xs shadow-2xl"
          @click.stop
        >
          <button
            class="menu-item flex w-full items-center gap-2 px-2.5 py-1.5 text-left hover:bg-accent"
            :class="characterFilter === '' ? 'bg-accent/60' : ''"
            @click="selectCharacter('')"
          >
            <span class="min-w-0 flex-1 truncate">全部角色</span>
            <span class="shrink-0 text-[11px] text-muted-foreground">{{ characterOptions.all }}</span>
          </button>
          <button
            v-for="option in characterOptions.roles"
            :key="option.value"
            class="menu-item flex w-full items-center gap-2 px-2.5 py-1.5 text-left hover:bg-accent"
            :class="characterFilter === option.value ? 'bg-accent/60' : ''"
            @click="selectCharacter(option.value)"
          >
            <span class="min-w-0 flex-1 truncate" :title="option.label">{{ option.label }}</span>
            <span class="shrink-0 text-[11px] text-muted-foreground">{{ option.count }}</span>
          </button>
          <button
            v-if="characterOptions.unknown > 0"
            class="menu-item flex w-full items-center gap-2 px-2.5 py-1.5 text-left hover:bg-accent"
            :class="characterFilter === UNKNOWN_CHARACTER_KEY ? 'bg-accent/60' : ''"
            @click="selectCharacter(UNKNOWN_CHARACTER_KEY)"
          >
            <span class="min-w-0 flex-1 truncate">{{ UNKNOWN_CHARACTER }}</span>
            <span class="shrink-0 text-[11px] text-muted-foreground">{{ characterOptions.unknown }}</span>
          </button>
        </div>
      </div>
      <span v-if="notice" class="ml-auto min-w-0 truncate text-[11px] text-muted-foreground" :title="notice">
        {{ notice }}
      </span>
    </div>

    <div v-if="loading" class="flex-1 px-6 py-4">
      <div v-for="index in 5" :key="index" class="flex animate-pulse items-center gap-4 border-b border-border/40 py-3">
        <div class="h-4 flex-1 rounded bg-muted" />
        <div class="size-6 rounded bg-muted" />
      </div>
    </div>
    <div v-else-if="visibleRows.length === 0" class="px-6 py-10 text-sm text-muted-foreground">
      还没有导入 mod。用「导入压缩包」，或把压缩包/目录拖进窗口。
    </div>

    <div
      v-else
      class="flex min-h-0 flex-1 flex-col overflow-y-auto min-[1024px]:flex-row min-[1024px]:overflow-hidden"
    >
      <!-- 左栏：mod 列表 -->
      <div class="flex min-h-0 w-full shrink-0 flex-col border-b border-border/60 min-[1024px]:w-1/3 min-[1024px]:border-b-0 min-[1024px]:border-r">
        <div class="min-h-0 flex-1 overflow-y-auto">
          <table class="w-full table-fixed border-collapse text-sm">
            <colgroup>
              <col />
              <col class="w-[44px]" />
            </colgroup>
            <thead class="sticky top-0 z-10 bg-card text-left text-xs text-muted-foreground">
              <tr>
                <th class="px-3 py-2 font-medium">名称</th>
                <th class="w-11 px-2 py-2 font-medium"></th>
              </tr>
            </thead>
            <tbody>
              <tr
                v-for="row in visibleRows"
                :key="row.key"
                class="cursor-pointer border-t border-border/60 transition-colors"
                :class="
                  selectedRowKey === row.key
                    ? 'bg-accent/70'
                    : rowActive(row)
                      ? 'bg-primary/5 hover:bg-accent/40'
                      : 'hover:bg-accent/40'
                "
                @click="selectRow(row)"
                @contextmenu.prevent.stop="openMenu($event, row)"
              >
                <td class="relative min-w-0 px-3 py-2">
                  <span
                    v-if="rowActive(row)"
                    class="absolute inset-y-1 left-0 w-1 rounded-full bg-primary"
                    aria-hidden="true"
                  />
                  <div :class="rowActive(row) ? '' : 'opacity-60'">
                    <input
                      v-if="editingId === rowEditKey(row)"
                      id="rrm-rename-input"
                      v-model="editingName"
                      class="w-full rounded border border-ring bg-background px-2 py-0.5 text-sm font-medium outline-none"
                      maxlength="120"
                      @click.stop
                      @keydown.enter.prevent="commitRenameRow(row)"
                      @keydown.esc.prevent="cancelRename"
                      @blur="commitRenameRow(row)"
                    />
                    <div v-else class="flex min-w-0 items-center gap-1.5">
                      <span
                        class="min-w-0 flex-1 cursor-text truncate font-medium"
                        :title="rowName(row)"
                        @dblclick.stop="startRenameRow(row)"
                      >
                        {{ rowName(row) }}
                      </span>
                      <span
                        v-if="row.kind === 'bundle'"
                        class="shrink-0 rounded-full bg-primary px-1.5 py-0.5 text-[10px] font-medium leading-none text-primary-foreground"
                      >
                        合集
                      </span>
                      <template v-if="rowEnabled(row) || rowHasSlotInstall(row)">
                        <span
                          v-if="rowEnabled(row)"
                          class="shrink-0 rounded-full border border-success/40 bg-success/15 px-1.5 py-0.5 text-[10px] font-medium leading-none text-success"
                        >
                          替换安装
                        </span>
                        <span
                          v-if="rowHasSlotInstall(row)"
                          class="shrink-0 rounded-full border border-info/40 bg-info/15 px-1.5 py-0.5 text-[10px] font-medium leading-none text-info"
                        >
                          槽位安装
                        </span>
                      </template>
                      <span
                        v-else
                        class="shrink-0 rounded-full border border-border bg-muted/60 px-1.5 py-0.5 text-[10px] font-medium leading-none text-muted-foreground"
                      >
                        未启用
                      </span>
                    </div>

                    <div class="mt-1 flex min-w-0 flex-wrap items-center gap-x-1.5 gap-y-1 text-[11px] text-muted-foreground">
                      <template v-if="rowDisplay(row).characters.length > 0">
                        <span
                          v-for="character in rowDisplay(row).characters"
                          :key="character"
                          class="rounded-full border border-border bg-muted/60 px-1.5 py-0.5 text-[10px] leading-none text-foreground/80"
                        >
                          {{ character }}
                        </span>
                      </template>
                      <span
                        v-else
                        class="rounded-full border border-border bg-muted/60 px-1.5 py-0.5 text-[10px] leading-none text-muted-foreground"
                      >
                        {{ UNKNOWN_CHARACTER }}
                      </span>
                      <span class="min-w-0 truncate" :title="rowDisplay(row).subtitle">
                        {{ rowDisplay(row).details }}
                      </span>
                    </div>

                    <div class="mt-1 flex min-w-0 flex-wrap items-center gap-x-2 gap-y-0.5 text-[10px] text-muted-foreground">
                      <span class="truncate">{{ rowDisplay(row).version }}</span>
                      <span class="truncate">· 导入 {{ rowDisplay(row).imported }}</span>
                      <span
                        v-if="rowConflicts(row).length > 0"
                        class="shrink-0 rounded-full border border-destructive/40 bg-destructive/15 px-1.5 py-0.5 text-[10px] font-medium leading-none text-destructive"
                        :title="`与 ${rowConflicts(row).length} 个资源冲突`"
                      >
                        冲突
                      </span>
                    </div>
                  </div>
                </td>
                <td class="px-2 py-2 text-right">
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
      </div>

      <!-- 中栏：选项 / 单个 mod 的选项文件 -->
      <div class="flex min-h-0 w-full shrink-0 flex-col border-b border-border/60 min-[1024px]:w-1/3 min-[1024px]:border-b-0 min-[1024px]:border-r">
        <template v-if="selectedRow?.kind === 'bundle' && bundlePicker">
          <div class="min-h-0 flex-1 overflow-y-auto p-3">
            <div class="mb-2 flex flex-wrap items-center justify-between gap-1.5 px-1">
              <span class="min-w-0 truncate text-[11px] text-muted-foreground">
                树形选项；组内单选，悬停看右侧预览与说明。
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
                type="checkbox"
                :checked="bundlePicker.selected.includes(row.mod.id)"
                :disabled="selectionBusy"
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
            </div>

            <div v-if="bundleRows.length === 0" class="px-2 py-6 text-xs text-muted-foreground">
              {{ bundleTree.top.length === 0 ? '这个合集没有可选择的选项。' : '没有匹配的选项。' }}
            </div>
          </div>
        </template>

        <template v-else-if="selectedRow?.kind === 'mod'">
          <div class="flex shrink-0 items-center gap-2 border-b border-border/50 px-3 py-2">
            <span class="text-xs font-medium">选项</span>
          </div>
          <div class="min-h-0 flex-1 overflow-y-auto p-3">
            <div
              class="tree-row flex cursor-default items-center gap-2 rounded-md bg-accent py-1.5 pr-2"
              :style="{ paddingLeft: '8px' }"
              :title="selectedModOptionLabel"
            >
              <span class="size-4 shrink-0" />
              <input
                class="tree-check shrink-0"
                type="radio"
                checked
                @click.prevent
              />
              <span class="min-w-0 flex-1 truncate text-sm">{{ selectedModOptionLabel }}</span>
            </div>
          </div>
        </template>

        <div v-else class="flex min-h-40 flex-1 items-center justify-center px-4 text-center text-xs text-muted-foreground">
          从左侧选择一个 mod 或合集查看选项
        </div>
      </div>

      <!-- 右栏：详细信息与安装/卸载 -->
      <div class="flex min-h-0 min-w-0 flex-1 flex-col">
        <div class="min-h-0 flex-1 overflow-y-auto p-4">
          <template v-if="detailMod">
            <div class="mb-3 flex h-56 w-full shrink-0 items-center justify-center overflow-hidden rounded-md border border-border bg-muted/20">
              <img
                v-if="detailPreview"
                :src="detailPreview"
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
            <p
              class="mt-3 line-clamp-[8] whitespace-pre-wrap break-words text-xs leading-relaxed text-muted-foreground"
              :title="hoveredDescription"
            >
              {{ hoveredDescription }}
            </p>
            <div
              v-if="translation?.awaitingConfirm && translation.modId === detailMod.id"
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

          <div
            v-if="selectedRow && rowConflicts(selectedRow).length > 0"
            class="mt-4 rounded-md border border-destructive/40 bg-destructive/5 p-3"
          >
            <div class="flex items-center gap-1.5 text-xs font-medium text-destructive">
              <AlertTriangle class="size-3.5 shrink-0" />
              冲突资源（{{ rowConflicts(selectedRow).length }}）
            </div>
            <div class="mt-2 space-y-2">
              <div
                v-for="conflict in rowConflicts(selectedRow)"
                :key="conflict.path"
                class="rounded border border-destructive/25 bg-background/60 px-2 py-1.5"
              >
                <div class="break-all font-mono text-[11px] text-destructive" :title="conflict.path">
                  {{ conflict.path }}
                </div>
                <div class="mt-1 flex flex-wrap items-center gap-1.5 text-[10px] text-muted-foreground">
                  <span>冲突 mod：</span>
                  <span
                    v-for="other in conflict.others"
                    :key="other.rowKey"
                    class="inline-flex items-center gap-1 rounded-full border px-1.5 py-0.5 leading-none"
                    :class="other.active
                      ? 'border-success/40 bg-success/15 text-success'
                      : 'border-border bg-muted/40 text-muted-foreground'"
                  >
                    {{ other.name }} · {{ installModeLabel(other.enabled, other.slot) }}
                  </span>
                </div>
              </div>
            </div>
          </div>

          <div v-if="isSf6 && selectedSlots.length > 0" class="mt-4 rounded-md border border-border/70 bg-muted/20 p-2">
            <div class="mb-1.5 flex items-center justify-between text-[11px] text-muted-foreground">
              <span>已安装槽位 {{ selectedSlots.length }} 个</span>
              <button class="text-primary hover:underline" @click="openSlotsManager">管理</button>
            </div>
            <div class="space-y-1">
              <div
                v-for="slot in selectedSlots"
                :key="slot.id"
                class="flex items-center gap-2 rounded bg-card/70 px-2 py-1 text-[11px]"
              >
                <span class="min-w-0 flex-1 truncate" :title="slot.relativeSource">{{ slot.character }} · {{ slot.name }}</span>
                <span class="shrink-0" :class="slotStateClass(slot.state)">{{ slotStateLabel(slot.state) }}</span>
                <button
                  class="shrink-0 rounded border border-border px-1.5 py-0.5 hover:bg-accent disabled:opacity-40"
                  :disabled="selectionBusy"
                  @click="uninstallSlot(slot)"
                >
                  卸载
                </button>
              </div>
            </div>
          </div>
          <div
            v-if="!detailMod"
            class="flex min-h-[320px] h-full flex-col items-center justify-center px-4 py-8 text-center"
          >
            <div v-if="!selectedRow" class="w-full max-w-xs">
              <div class="flex h-40 w-full items-center justify-center rounded-md border border-dashed border-border bg-muted/20 text-muted-foreground">
                <ImageIcon class="size-8 opacity-60" />
              </div>
              <h3 class="mt-3 text-sm font-medium">选择后查看详细信息</h3>
              <p class="mt-1 text-xs leading-relaxed text-muted-foreground">
                选中后查看预览、选项、角色/插槽、版本、导入时间、冲突与安装/卸载。
              </p>
              <div class="mt-3 flex flex-wrap justify-center gap-1.5 text-[10px] text-muted-foreground">
                <span
                  v-for="hint in ['预览', '选项', '角色/插槽', '版本', '导入时间', '冲突', '安装/卸载']"
                  :key="hint"
                  class="rounded-full border border-border bg-muted/40 px-2 py-0.5"
                >
                  {{ hint }}
                </span>
              </div>
            </div>
            <div v-else class="text-xs text-muted-foreground">暂无可预览的选项</div>
          </div>
        </div>

        <div
          v-if="selectedRow"
          class="flex shrink-0 flex-wrap items-center gap-2 border-t border-border/60 px-3 py-2.5"
        >
          <span v-if="selectedRow.kind === 'bundle'" class="text-[11px] text-muted-foreground">
            已选 {{ bundlePicker?.selected.length ?? 0 }} 个
          </span>
          <div class="ml-auto flex flex-wrap items-center gap-2">
            <button
              v-if="isSf6"
              class="toolbar-button"
              :disabled="selectionBusy || !canInstallSlotSource"
              @click="requestInstallSlot"
            >
              安装为服装槽位
            </button>
            <button
              v-if="showUninstallAction"
              class="toolbar-button"
              :disabled="selectionBusy || !canUninstallSelected"
              @click="uninstallSelected"
            >
              卸载
            </button>
            <button
              v-else
              class="toolbar-button primary"
              :disabled="selectionBusy || !canInstallSelected"
              @click="installSelected"
            >
              安装
            </button>
          </div>
        </div>
      </div>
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

    <div
      v-if="slotsModalOpen"
      class="fixed inset-0 z-50 flex items-center justify-center bg-black/60 p-6"
      @click.self="slotsModalOpen = false"
    >
      <div class="flex max-h-[82vh] w-full max-w-2xl flex-col rounded-xl border border-border bg-card shadow-2xl">
        <div class="flex shrink-0 items-center gap-2 border-b border-border/60 px-4 py-3">
          <Shirt class="size-4 text-muted-foreground" />
          <h2 class="text-sm font-semibold">SF6 服装槽位</h2>
          <span class="text-xs text-muted-foreground">{{ slotsReport?.slots.length ?? 0 }} 个</span>
          <button
            class="ml-auto rounded border border-border px-2 py-0.5 text-[11px] hover:bg-accent"
            @click="slotsModalOpen = false"
          >
            关闭
          </button>
        </div>
        <div class="min-h-0 flex-1 overflow-y-auto p-3">
          <p
            v-if="!(slotsReport?.slots.length ?? 0)"
            class="px-1 py-6 text-center text-xs text-muted-foreground"
          >
            还没有通过 RRM 安装的服装槽位。
          </p>
          <div v-else class="space-y-1.5">
            <div
              v-for="slot in slotsReport?.slots ?? []"
              :key="slot.id"
              class="flex flex-wrap items-center gap-2 rounded-md border border-border/60 bg-background/40 px-3 py-2 text-xs"
            >
              <div class="min-w-0 flex-1">
                <div class="truncate font-medium">{{ slot.character }} · {{ slot.name }}</div>
                <div class="truncate text-[11px] text-muted-foreground" :title="slot.relativeSource">
                  来源：{{ slot.sourceName }}
                  <template v-if="slot.optionNames.length > 1">
                    · 选项：{{ slot.optionNames.join(' / ') }}
                  </template>
                </div>
                <div class="mt-0.5 truncate text-[11px]" :class="slotStateClass(slot.state)">
                  {{ slotStateLabel(slot.state) }}
                  <template v-if="slot.loaderLabel"> · {{ slot.loaderLabel }}</template>
                  <template v-if="slot.warnings.length > 0"> · {{ slot.warnings[0] }}</template>
                </div>
              </div>
              <button
                class="shrink-0 rounded border border-border px-2 py-1 text-[11px] hover:bg-accent disabled:opacity-40"
                :disabled="selectionBusy"
                @click="uninstallSlot(slot)"
              >
                卸载
              </button>
            </div>
          </div>
        </div>
      </div>
    </div>

    <div
      v-if="slotDialog"
      class="fixed inset-0 z-[55] flex items-center justify-center bg-black/60 p-6"
      @click.self="!slotDialog.busy && (slotDialog = null)"
    >
      <div class="w-full max-w-md rounded-xl border border-border bg-card p-5 shadow-2xl">
        <h2 class="text-sm font-semibold">安装为服装槽位</h2>
        <p class="mt-1 text-xs text-muted-foreground">来源：{{ slotDialog.sourceName }}</p>

        <div class="mt-3">
          <div class="mb-1 text-[11px] font-medium text-muted-foreground">目标角色</div>
          <div
            v-if="slotDialog.inspection.characters.length === 1"
            class="rounded border border-border bg-muted/20 px-2.5 py-1.5 text-xs"
          >
            {{ slotDialog.inspection.characters[0].character }}
            <span class="text-muted-foreground">（{{ slotDialog.inspection.characters[0].fileCount }} 个文件）</span>
          </div>
          <div v-else class="space-y-1">
            <label
              v-for="character in slotDialog.inspection.characters"
              :key="character.characterCode"
              class="flex cursor-pointer items-center gap-2 rounded border border-border px-2.5 py-1.5 text-xs"
              :class="slotDialog.character === character.character ? 'border-primary bg-primary/10' : 'hover:bg-accent/40'"
            >
              <input
                v-model="slotDialog.character"
                class="tree-check shrink-0"
                type="radio"
                name="slot-character"
                :value="character.character"
                :disabled="slotDialog.busy"
              />
              <span class="min-w-0 flex-1 truncate">{{ character.character }}</span>
              <span class="text-[11px] text-muted-foreground">{{ character.fileCount }} 个文件</span>
            </label>
          </div>
        </div>

        <div class="mt-3">
          <label class="mb-1 block text-[11px] font-medium text-muted-foreground">槽位名称</label>
          <input
            v-model="slotDialog.outfitName"
            class="w-full rounded-md border border-border bg-background px-2.5 py-1.5 text-xs outline-none focus:ring-1 focus:ring-ring"
            maxlength="120"
            :disabled="slotDialog.busy"
            placeholder="输入槽位名称"
          />
          <p v-if="slotDialogExisting" class="mt-1 text-[11px] text-warning">
            已存在 RRM 管理的同名槽位「{{ slotDialogExisting.character }} / {{ slotDialogExisting.name }}」，确认后会更新原槽位。
          </p>
        </div>

        <ul
          v-if="slotDialog.inspection.warnings.length > 0"
          class="mt-2 list-disc space-y-0.5 pl-4 text-[11px] text-muted-foreground"
        >
          <li v-for="warning in slotDialog.inspection.warnings" :key="warning">{{ warning }}</li>
        </ul>
        <p v-if="slotDialog.error" class="mt-2 text-[11px] text-destructive">{{ slotDialog.error }}</p>

        <div class="mt-4 flex justify-end gap-2">
          <button class="toolbar-button" :disabled="slotDialog.busy" @click="slotDialog = null">取消</button>
          <button class="toolbar-button primary" :disabled="slotDialog.busy" @click="confirmSlotDialog">
            {{ slotDialog.busy ? '安装中…' : '确认安装' }}
          </button>
        </div>
      </div>
    </div>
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
