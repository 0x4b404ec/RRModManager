<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import {
  Settings,
  FolderTree,
  Info,
  Gamepad2,
  Plus,
  RefreshCw,
  Download,
  RotateCw,
  Link2,
  HardDrive,
  KeyRound,
  ChevronDown,
  X,
  Sun,
  Moon,
  Monitor,
} from '@lucide/vue'
import { rpc, windowApi, openExternal } from '../rpc'
import { runJob, type JobProgress } from '../jobs'
import { formatBytes } from '../format'
import { applyUpdate, updateState } from '../update'
import Progress from '../components/ui/Progress.vue'
import ConfirmDialog from '../components/ui/ConfirmDialog.vue'
import type {
  AppInfo,
  BepInExStatus,
  GameDefinition,
  PresetInfo,
  PrerequisiteStatus,
  SlotsLoaderInstallResult,
  SlotsLoaderStatus,
  SlotsLoaderUninstallResult,
  SlotsStatusReport,
  ThemeMode,
} from '../types'
const props = defineProps<{
  info: AppInfo | null
  presets: PresetInfo[]
  games: GameDefinition[]
  themeMode: ThemeMode
}>()
const emit = defineEmits<{
  (event: 'changed'): void
  (event: 'registerPreset', presetId: string): void
  (event: 'setTheme', theme: ThemeMode): void
}>()

const themeOptions: Array<{ mode: ThemeMode; label: string; icon: typeof Sun }> = [
  { mode: 'system', label: '跟随系统', icon: Monitor },
  { mode: 'light', label: '浅色', icon: Sun },
  { mode: 'dark', label: '深色', icon: Moon },
]

const enabledPresetCount = computed(() => props.presets.filter((preset) => railVisible(preset)).length)
const supportedExpanded = ref(false)

const componentGameKey = ref('')
const componentGameMenuOpen = ref(false)
const componentGames = computed(() => props.games)
const componentGame = computed(
  () => props.games.find((game) => game.key === componentGameKey.value) ?? props.games[0] ?? null,
)
const prerequisites = ref<PrerequisiteStatus[]>([])
const selectedPrerequisite = computed(() =>
  componentGame.value
    ? prerequisites.value.find((item) => item.gameKey === componentGame.value?.key) ?? null
    : null,
)
const selectedBepInEx = computed(() =>
  componentGame.value
    ? bepInExStatuses.value.find((item) => item.gameKey === componentGame.value?.key) ?? null
    : null,
)
const isSelectedSf6 = computed(() => {
  const game = componentGame.value
  return !!game && (game.key === 'sf6' || game.presetId === 'sf6')
})

function selectComponentGame(gameKey: string) {
  componentGameKey.value = gameKey
  componentGameMenuOpen.value = false
}

function closeComponentGameMenu() {
  componentGameMenuOpen.value = false
}

const closeToTray = ref(false)
const prereqBusy = ref<string | null>(null)
const prereqProgress = ref<JobProgress | null>(null)
const prereqMessage = ref<string | null>(null)
const prereqNote = ref<string | null>(null)
const cleanupTarget = ref<PrerequisiteStatus | null>(null)
const cleanupStep = ref<1 | 2>(1)
let prereqRefreshTimer: number | null = null

// ---- SF6 Slots Loader（仅当前选中游戏为 SF6 时显示/加载） ----
const slotsGame = computed(() => (isSelectedSf6.value ? componentGame.value : null))
const slotsLoader = ref<SlotsLoaderStatus | null>(null)
const slotsLoaderBusy = ref<'install' | 'uninstall' | null>(null)
const slotsLoaderProgress = ref<JobProgress | null>(null)
const slotsLoaderMessage = ref<string | null>(null)
const slotsLoaderNote = ref<string | null>(null)
const slotsLoaderConfirm = ref<{
  kind: 'uninstall' | 'conflict' | 'reframework'
  packagePath?: string | null
  conflicts?: string[]
} | null>(null)

// ---- BepInEx 运行环境 ----
const bepInExStatuses = ref<BepInExStatus[]>([])
const bepInExBusy = ref<string | null>(null)
const bepInExProgress = ref<JobProgress | null>(null)
const bepInExMessage = ref<string | null>(null)
const bepInExNote = ref<string | null>(null)
const bepInExCleanupTarget = ref<BepInExStatus | null>(null)

// ---- 存储维护 ----
interface BackupStatus {
  fileCount: number
  bytes: number
  orphanCount: number
  orphanBytes: number
}

const backupStatus = ref<BackupStatus | null>(null)
const backupBusy = ref(false)
const backupMessage = ref<string | null>(null)
const backupNote = ref<string | null>(null)
const backupConfirm = ref(false)

async function loadBackupStatus() {
  try {
    backupStatus.value = await rpc.call<BackupStatus>('backup.status')
  } catch (caught) {
    backupMessage.value = caught instanceof Error ? caught.message : String(caught)
  }
}

async function runBackupCleanup() {
  backupConfirm.value = false
  backupBusy.value = true
  backupMessage.value = null
  backupNote.value = null
  try {
    const result = await rpc.call<{ removedFiles: number; removedBytes: number }>('backup.cleanup')
    backupNote.value = `已清理 ${result.removedFiles} 个文件，释放 ${formatBytes(result.removedBytes)}`
    await loadBackupStatus()
  } catch (caught) {
    backupMessage.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    backupBusy.value = false
  }
}

async function loadBepInExStatuses() {
  try {
    bepInExStatuses.value = await rpc.call<BepInExStatus[]>('bepinex.list')
  } catch (caught) {
    bepInExMessage.value = caught instanceof Error ? caught.message : String(caught)
  }
}

function mergeStatuses<T extends { gameKey: string }>(current: T[], updated: T[]): T[] {
  const map = new Map(current.map((item) => [item.gameKey, item]))
  for (const item of updated) {
    map.set(item.gameKey, item)
  }
  return [...map.values()]
}

async function checkBepInEx(gameKey?: string) {
  const key = gameKey ?? componentGame.value?.key
  if (!key) return
  bepInExBusy.value = 'check'
  bepInExMessage.value = null
  bepInExNote.value = null
  try {
    const updated = await runJob<BepInExStatus[]>('bepinex.check', { gameKey: key }, (progress) => {
      bepInExProgress.value = progress
    })
    bepInExStatuses.value = mergeStatuses(bepInExStatuses.value, updated)
  } catch (caught) {
    bepInExMessage.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    bepInExBusy.value = null
    bepInExProgress.value = null
  }
}

async function installBepInEx(gameKey: string) {
  bepInExBusy.value = `${gameKey}:install`
  bepInExMessage.value = null
  bepInExNote.value = null
  bepInExProgress.value = null
  try {
    await runJob<BepInExStatus>('bepinex.install', { gameKey }, (progress) => {
      bepInExProgress.value = progress
    })
    await loadBepInExStatuses()
    bepInExNote.value = 'BepInEx 已安装/更新，首次启动游戏后会生成 config 与缓存'
    window.dispatchEvent(new CustomEvent('rrm:changed'))
  } catch (caught) {
    bepInExMessage.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    bepInExBusy.value = null
    bepInExProgress.value = null
  }
}

function askBepInExCleanup(item: BepInExStatus) {
  bepInExCleanupTarget.value = item
}

async function runBepInExCleanup(item: BepInExStatus) {
  bepInExCleanupTarget.value = null
  bepInExBusy.value = `${item.gameKey}:cleanup`
  bepInExMessage.value = null
  bepInExNote.value = null
  bepInExProgress.value = null
  try {
    const result = await runJob<{ removed: string[]; failed: string[] }>(
      'bepinex.cleanup',
      { gameKey: item.gameKey },
      (progress) => {
        bepInExProgress.value = progress
      },
    )
    await loadBepInExStatuses()
    window.dispatchEvent(new CustomEvent('rrm:changed'))
    if (result.failed.length > 0) {
      bepInExMessage.value = `清理未完成：${result.failed.slice(0, 3).join('；')}`
    } else {
      bepInExNote.value = 'BepInEx 加载器已清理，plugins/config 保留'
    }
  } catch (caught) {
    bepInExMessage.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    bepInExBusy.value = null
    bepInExProgress.value = null
  }
}

const bepInExPercent = computed(() => {
  const job = bepInExProgress.value
  if (!job?.total || job.current == null) return null
  return Math.min(100, Math.round((job.current / job.total) * 100))
})

const bepInExText = computed(() => {
  const job = bepInExProgress.value
  if (!job) return ''
  const stage = job.stage === 'download'
    ? '下载'
    : job.stage === 'install'
      ? '安装'
      : job.stage === 'cleanup'
        ? '清理'
        : job.stage
  const counter = job.total && job.current != null
    ? ` ${job.current}/${job.total}`
    : ''
  return `${stage}${counter}${job.message ? ` · ${job.message}` : ''}`
})

const prereqPercent = computed(() => {
  const job = prereqProgress.value
  if (!job?.total || job.current == null) return null
  return Math.min(100, Math.round((job.current / job.total) * 100))
})

const prereqText = computed(() => {
  const job = prereqProgress.value
  if (!job) return ''
  const stage = job.stage === 'download' ? '下载' : job.stage === 'install' ? '安装' : job.stage
  if (job.total && job.current != null) {
    return `${stage} ${formatBytes(job.current)} / ${formatBytes(job.total)} · ${prereqPercent.value}%`
  }
  return job.message ? `${stage} · ${job.message}` : stage
})

const slotsLoaderPercent = computed(() => {
  const job = slotsLoaderProgress.value
  if (!job?.total || job.current == null) return null
  return Math.min(100, Math.round((job.current / job.total) * 100))
})

const slotsLoaderText = computed(() => {
  const job = slotsLoaderProgress.value
  if (!job) return ''
  const stage = job.stage === 'download' ? '下载' : job.stage === 'extract' ? '解包' : job.stage === 'install' ? '安装' : job.stage
  if (job.total && job.current != null && job.stage === 'download') {
    return `${stage} ${formatBytes(job.current)} / ${formatBytes(job.total)} · ${slotsLoaderPercent.value}%${job.message ? ` · ${job.message}` : ''}`
  }
  const counter = job.total && job.current != null ? ` ${job.current}/${job.total}` : ''
  return `${stage}${counter}${job.message ? ` · ${job.message}` : ''}`
})

const slotsConfirmTitle = computed(() => {
  switch (slotsLoaderConfirm.value?.kind) {
    case 'uninstall':
      return '卸载 SF6 Slots Loader'
    case 'conflict':
      return '覆盖已有文件前确认'
    case 'reframework':
      return '需要先安装 REFramework'
    default:
      return ''
  }
})

const slotsConfirmMessage = computed(() => {
  const action = slotsLoaderConfirm.value
  if (!action) return ''
  if (action.kind === 'uninstall') {
    return '将删除 RRM 安装的 SF6 Slots Loader 文件。\n外部修改过的文件、所有服装槽位以及配置都会保留。'
  }
  if (action.kind === 'conflict') {
    const list = (action.conflicts ?? []).slice(0, 8).map((path) => `· ${path}`).join('\n')
    const more = (action.conflicts?.length ?? 0) > 8 ? `\n… 共 ${action.conflicts?.length ?? 0} 个文件` : ''
    return `以下已有文件不是由 RRM 管理或已被修改：\n${list}${more}\n\n确认后会先备份到 data/slots/loader/backups，再覆盖这些文件。`
  }
  return '安装 SF6 Slots Loader 需要 REFramework。是否先安装 REFramework，再继续安装 SF6 Slots Loader？'
})

const slotsConfirmLabel = computed(() => {
  switch (slotsLoaderConfirm.value?.kind) {
    case 'uninstall':
      return '卸载'
    case 'conflict':
      return '备份并覆盖'
    case 'reframework':
      return '安装并继续'
    default:
      return '确定'
  }
})

async function loadSlotsLoader() {
  const game = slotsGame.value
  if (!game) {
    slotsLoader.value = null
    return
  }
  try {
    const status = await rpc.call<SlotsStatusReport>('slots.status', { gameKey: game.key })
    slotsLoader.value = status.loader
  } catch (caught) {
    slotsLoaderMessage.value = caught instanceof Error ? caught.message : String(caught)
  }
}

function requestSlotsLoaderInstall(packagePath: string | null = null) {
  const game = slotsGame.value
  if (!game || slotsLoaderBusy.value) return
  slotsLoaderMessage.value = null
  slotsLoaderNote.value = null
  if (slotsLoader.value && !slotsLoader.value.reframeworkInstalled) {
    slotsLoaderConfirm.value = { kind: 'reframework', packagePath }
    return
  }
  void performSlotsLoaderInstall(packagePath, false, false)
}

async function performSlotsLoaderInstall(
  packagePath: string | null,
  allowOverwrite: boolean,
  installReframeworkFirst: boolean,
) {
  const game = slotsGame.value
  if (!game) return
  slotsLoaderBusy.value = 'install'
  slotsLoaderProgress.value = null
  slotsLoaderMessage.value = null
  slotsLoaderNote.value = null
  try {
    if (installReframeworkFirst) {
      await runJob<PrerequisiteStatus>('prereq.installReframework', { gameKey: game.key }, (progress) => {
        slotsLoaderProgress.value = progress
      })
      await loadPrerequisites()
      window.dispatchEvent(new CustomEvent('rrm:changed'))
    }

    const result = await runJob<SlotsLoaderInstallResult>(
      'slots.loader.install',
      { gameKey: game.key, packagePath: packagePath ?? null, allowOverwrite },
      (progress) => {
        slotsLoaderProgress.value = progress
      },
    )
    if (result.needsConfirmation && result.conflicts.length > 0 && !result.installed) {
      slotsLoaderConfirm.value = { kind: 'conflict', packagePath, conflicts: result.conflicts }
      return
    }

    slotsLoaderNote.value = result.installed
      ? `SF6 Slots Loader ${result.version ?? ''} 已安装${result.backupDirectory ? '（冲突文件已备份）' : ''}`
      : 'SF6 Slots Loader 未发生变化'
    await Promise.all([loadSlotsLoader(), loadPrerequisites()])
    window.dispatchEvent(new CustomEvent('rrm:changed'))
  } catch (caught) {
    slotsLoaderMessage.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    slotsLoaderBusy.value = null
    slotsLoaderProgress.value = null
  }
}

function requestSlotsLoaderUninstall() {
  if (!slotsGame.value || slotsLoaderBusy.value) return
  slotsLoaderMessage.value = null
  slotsLoaderNote.value = null
  slotsLoaderConfirm.value = { kind: 'uninstall' }
}

async function performSlotsLoaderUninstall() {
  const game = slotsGame.value
  if (!game) return
  slotsLoaderBusy.value = 'uninstall'
  slotsLoaderProgress.value = null
  slotsLoaderMessage.value = null
  slotsLoaderNote.value = null
  try {
    const result = await rpc.call<SlotsLoaderUninstallResult>('slots.loader.uninstall', { gameKey: game.key })
    slotsLoaderNote.value = result.preservedFiles.length > 0
      ? `已卸载 SF6 Slots Loader，保留 ${result.preservedFiles.length} 个被外部修改的文件`
      : '已卸载 SF6 Slots Loader；服装槽位与配置已保留'
    await loadSlotsLoader()
    window.dispatchEvent(new CustomEvent('rrm:changed'))
  } catch (caught) {
    slotsLoaderMessage.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    slotsLoaderBusy.value = null
    slotsLoaderProgress.value = null
  }
}

async function pickLocalSlotsZip() {
  if (!slotsGame.value || slotsLoaderBusy.value) return
  try {
    const path = await rpc.call<string | null>('file.pickArchive')
    if (path) {
      requestSlotsLoaderInstall(path)
    }
  } catch (caught) {
    slotsLoaderMessage.value = caught instanceof Error ? caught.message : String(caught)
  }
}

function confirmSlotsAction() {
  const action = slotsLoaderConfirm.value
  slotsLoaderConfirm.value = null
  if (!action) return
  if (action.kind === 'uninstall') {
    void performSlotsLoaderUninstall()
  } else if (action.kind === 'conflict') {
    void performSlotsLoaderInstall(action.packagePath ?? null, true, false)
  } else {
    void performSlotsLoaderInstall(action.packagePath ?? null, false, true)
  }
}

watch(
  () => props.games.map((game) => game.key).join('|'),
  () => {
    if (!props.games.some((game) => game.key === componentGameKey.value)) {
      componentGameKey.value = props.games[0]?.key ?? ''
    }
  },
  { immediate: true },
)

watch(
  () => componentGame.value?.key,
  () => {
    prereqMessage.value = null
    prereqNote.value = null
    bepInExMessage.value = null
    bepInExNote.value = null
    slotsLoaderMessage.value = null
    slotsLoaderNote.value = null
    componentGameMenuOpen.value = false
    void loadSlotsLoader()
  },
)

onMounted(async () => {
  window.addEventListener('click', closeComponentGameMenu)
  try {
    const settings = await rpc.call<{ closeToTray: boolean }>('ui.settings.get')
    closeToTray.value = settings.closeToTray
  } catch {
    closeToTray.value = false
  }

  await Promise.all([loadPrerequisites(), loadBepInExStatuses(), loadBackupStatus(), loadSlotsLoader()])
  // 游戏可能在使用设置页时启动/退出；定期刷新状态，避免按钮状态过期。
  prereqRefreshTimer = window.setInterval(() => {
    void loadPrerequisites()
    void loadBepInExStatuses()
    void loadSlotsLoader()
  }, 5000)
})

onBeforeUnmount(() => {
  window.removeEventListener('click', closeComponentGameMenu)
  if (prereqRefreshTimer !== null) {
    window.clearInterval(prereqRefreshTimer)
    prereqRefreshTimer = null
  }
})

async function loadPrerequisites() {
  try {
    prerequisites.value = await rpc.call<PrerequisiteStatus[]>('prereq.list')
  } catch (caught) {
    prereqMessage.value = caught instanceof Error ? caught.message : String(caught)
  }
}

async function checkPrerequisites(gameKey?: string) {
  const key = gameKey ?? componentGame.value?.key
  if (!key) return
  prereqBusy.value = 'check'
  prereqMessage.value = null
  prereqNote.value = null
  try {
    const updated = await runJob<PrerequisiteStatus[]>('prereq.check', { gameKey: key }, (progress) => {
      prereqProgress.value = progress
    })
    prerequisites.value = mergeStatuses(prerequisites.value, updated)
  } catch (caught) {
    prereqMessage.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    prereqBusy.value = null
    prereqProgress.value = null
  }
}

async function installPrerequisite(gameKey: string, component: 'reframework' | 'firstnatives') {
  const method = component === 'reframework'
    ? 'prereq.installReframework'
    : 'prereq.installFirstNatives'
  prereqBusy.value = `${gameKey}:${component}`
  prereqProgress.value = null
  prereqMessage.value = null
  prereqNote.value = null
  try {
    await runJob<PrerequisiteStatus>(method, { gameKey }, (progress) => {
      prereqProgress.value = progress
    })
    await loadPrerequisites()
    // 安装会改变 games.list 的 REFramework/松散加载状态，通知外层刷新左栏与 mod 库提示。
    window.dispatchEvent(new CustomEvent('rrm:changed'))
  } catch (caught) {
    prereqMessage.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    prereqBusy.value = null
    prereqProgress.value = null
  }
}

async function enableLooseLoader(gameKey: string) {
  prereqBusy.value = `${gameKey}:loose`
  prereqMessage.value = null
  prereqNote.value = null
  try {
    await rpc.call('prereq.enableLoose', { gameKey })
    await loadPrerequisites()
    window.dispatchEvent(new CustomEvent('rrm:changed'))
  } catch (caught) {
    prereqMessage.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    prereqBusy.value = null
  }
}

function askCleanup(item: PrerequisiteStatus) {
  cleanupTarget.value = item
  cleanupStep.value = 1
}

function cancelCleanup() {
  cleanupTarget.value = null
  cleanupStep.value = 1
}

function confirmCleanupStep() {
  const item = cleanupTarget.value
  if (!item) {
    return
  }

  // 没有安装记录时无法确认 dinput8 来源，按 Q2 C 再确认一次。
  if (cleanupStep.value === 1 && !item.installedVersion) {
    cleanupStep.value = 2
    return
  }

  void runCleanup(item)
}

async function runCleanup(item: PrerequisiteStatus) {
  cleanupTarget.value = null
  cleanupStep.value = 1
  prereqBusy.value = `${item.gameKey}:cleanup`
  prereqProgress.value = null
  prereqMessage.value = null
  prereqNote.value = null
  try {
    const result = await runJob<{ removed: string[]; failed: string[] }>(
      'prereq.cleanup',
      { gameKey: item.gameKey },
      (progress) => {
        prereqProgress.value = progress
      },
    )
    await loadPrerequisites()
    // 清理会改变 games.list 的前置状态，通知外层刷新 mod 库提示。
    window.dispatchEvent(new CustomEvent('rrm:changed'))
    if (result.failed.length > 0) {
      prereqMessage.value = `清理未完成：${result.failed.slice(0, 3).join('；')}`
    } else {
      prereqNote.value = result.removed.length > 0 ? 'REFramework 已清理' : '没有可清理的 REFramework 文件'
    }
  } catch (caught) {
    prereqMessage.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    prereqBusy.value = null
    prereqProgress.value = null
  }
}

const cleanupGameName = computed(() => {
  const item = cleanupTarget.value
  if (!item) return ''
  return games.find((game) => game.key === item.gameKey)?.displayName ?? item.gameKey
})

const cleanupMessage = computed(() => {
  if (!cleanupTarget.value) return ''
  if (cleanupStep.value === 2) {
    return '这些文件没有本程序的安装记录，无法确认 dinput8.dll 是否由本程序安装。删除后无法自动还原，是否仍要清理？'
  }

  return [
    `将清理 ${cleanupGameName.value} 的 REFramework：`,
    '· dinput8.dll',
    '· re2_fw_config.txt',
    '· reframework/（含插件与日志）',
    '· reframework_revision.txt / reframework_*.txt',
    '· openvr_api.dll / openxr_loader.dll（如果存在）',
    '· data/prerequisites 下该游戏的下载包、state 和备份',
    '',
    'mod、游戏存档和游戏本体不会被删除。',
  ].join('\n')
})

async function setCloseBehavior(value: boolean) {
  closeToTray.value = value
  try {
    const result = await rpc.call<{ closeToTray: boolean }>('window.setCloseBehavior', { closeToTray: value })
    closeToTray.value = result.closeToTray
  } catch {
    // 宿主未实现时保持本地值。
  }
}

const repository = 'https://github.com/0x4b404ec/RRModManager'
const links = [
  { label: '帮助文档', action: '打开 docs', url: `${repository}/tree/main/docs` },
  { label: '源代码', action: 'GitHub 仓库', url: repository },
  { label: '问题反馈', action: '提交 Issue', url: `${repository}/issues` },
  { label: '更新日志', action: 'CHANGELOG', url: `${repository}/blob/main/CHANGELOG.md` },
]

const thirdParty = [
  'REFramework（praydog，MIT）— 松散文件/pak_mods 加载',
  'SF6 Slots Loader（Wael3rd/ZZtaii，MIT）— SF6 额外服装槽位加载',
  'BepInEx（BepInEx team，LGPL-2.1）— Unity/BepInEx 插件加载',
  'SharpCompress（MIT）— zip/7z/rar 解包',
  'Vue 3 / Vite / Tailwind CSS / shadcn-vue 约定（MIT）— 界面',
  'Microsoft Edge WebView2 — 界面渲染宿主',
]

const versionLine = computed(() => {
  const version = props.info?.version ?? '—'
  const distribution = props.info?.distribution ?? '—'
  const commit = props.info?.commit ? ` · ${props.info.commit.slice(0, 7)}` : ''
  return `版本 v${version}（${distribution}）${commit}`
})

// ---- 更新 ----
interface UpdateCheck {
  current: string
  latest: string
  isNewer: boolean
  tagName: string
  releaseUrl: string
  notes?: string | null
  distribution: string
  canSelfUpdate: boolean
  packageSize: number
}

const update = ref<UpdateCheck | null>(null)
const checkError = ref<string | null>(null)
const checking = ref(false)

const updatePercent = computed(() => {
  const job = updateState.job
  if (!job?.total || job.current == null) return null
  return Math.min(100, Math.round((job.current / job.total) * 100))
})

const updateJobText = computed(() => {
  const job = updateState.job
  if (!job) return ''
  if (job.total && job.current != null) {
    const source = job.message ? ` · ${job.message}` : ''
    return `${job.stage} ${formatBytes(job.current)} / ${formatBytes(job.total)} · ${updatePercent.value}%${source}`
  }
  return job.message ? `${job.stage} · ${job.message}` : job.stage
})

const updateSizeText = computed(() =>
  update.value?.packageSize ? `（${formatBytes(update.value.packageSize)}）` : '',
)

const updateErrorText = computed(() => checkError.value ?? updateState.error)

async function checkUpdate() {
  checking.value = true
  checkError.value = null
  try {
    update.value = await rpc.call<UpdateCheck>('update.check')
  } catch (caught) {
    checkError.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    checking.value = false
  }
}

// ---- Nexus 账号 ----
const nexusKey = ref('')
const nexusHasKey = ref(false)
const nexusBusy = ref(false)
const nexusMessage = ref<string | null>(null)

async function loadNexusStatus() {
  try {
    const status = await rpc.call<{ hasKey: boolean }>('nexus.status')
    nexusHasKey.value = status.hasKey
  } catch {
    nexusHasKey.value = false
  }
}

async function saveNexusKey() {
  const key = nexusKey.value.trim()
  if (!key) {
    nexusMessage.value = '先粘贴 API key'
    return
  }

  nexusBusy.value = true
  nexusMessage.value = '正在校验…'
  try {
    const result = await rpc.call<{ hasKey: boolean; valid: boolean | null; message?: string | null }>(
      'nexus.saveKey',
      { apiKey: key },
    )
    nexusHasKey.value = result.hasKey
    nexusKey.value = ''
    nexusMessage.value = result.valid === true ? '已保存，key 校验通过' : `已保存，但校验失败：${result.message ?? '未知原因'}`
  } catch (caught) {
    nexusMessage.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    nexusBusy.value = false
  }
}

async function clearNexusKey() {
  nexusBusy.value = true
  try {
    await rpc.call('nexus.clearKey')
    nexusHasKey.value = false
    nexusMessage.value = '已删除本地保存的 key'
  } finally {
    nexusBusy.value = false
  }
}

// ---- nxm:// ----
interface ProtocolStatus {
  registered: boolean
  command: string
}

const protocol = ref<ProtocolStatus | null>(null)
const protocolBusy = ref(false)
const protocolError = ref<string | null>(null)

onMounted(async () => {
  try {
    protocol.value = await rpc.call<ProtocolStatus>('protocol.status')
  } catch {
    // 浏览器 Mock 或宿主未实现时保持空状态。
  }

  await loadNexusStatus()
})

async function toggleProtocol() {
  protocolBusy.value = true
  protocolError.value = null
  try {
    protocol.value = await rpc.call<ProtocolStatus>('protocol.set', { enabled: !protocol.value?.registered })
  } catch (caught) {
    protocolError.value = caught instanceof Error ? caught.message : String(caught)
  } finally {
    protocolBusy.value = false
  }
}

function gameFor(preset: PresetInfo) {
  return props.games.find((game) => game.presetId === preset.id) ?? null
}

function modeLabel(mode: string) {
  return mode === 'pakMods'
    ? 'pak'
    : mode === 'loose'
      ? '松散文件'
      : mode === 'plugins'
        ? 'BepInEx'
        : mode
}

function railVisible(preset: PresetInfo) {
  const game = gameFor(preset)
  return game ? !game.hiddenInRail : preset.pinned
}

async function togglePinned(preset: PresetInfo, visible: boolean) {
  const game = gameFor(preset)
  if (game) {
    // 已添加的游戏只隐藏左栏图标，注册和 mod 不受影响。
    await rpc.call('games.setRailVisible', { gameKey: game.key, visible })
  } else {
    await rpc.call('games.setPinned', { presetId: preset.id, pinned: visible })
  }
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
          <p class="text-sm text-muted-foreground">支持的游戏、Nexus 账号与链接、关于与更新。</p>
        </div>
      </div>
    </header>

    <div class="flex-1 space-y-4 overflow-auto px-8 py-6">
      <div class="rounded-xl border border-border/70 bg-card/50">
        <div class="flex items-center gap-2 border-b border-border/60 px-5 py-3">
          <Sun class="size-4 text-muted-foreground" />
          <span class="text-sm font-medium">外观</span>
          <span class="text-xs text-muted-foreground">跟随系统或手动选择明暗</span>
        </div>
        <div class="grid grid-cols-3 gap-2 p-4">
          <button
            v-for="option in themeOptions"
            :key="option.mode"
            class="flex items-center justify-center gap-2 rounded-lg border px-3 py-2 text-xs transition-colors"
            :class="themeMode === option.mode
              ? 'border-primary bg-primary/10 text-foreground'
              : 'border-border text-muted-foreground hover:bg-accent'"
            @click="emit('setTheme', option.mode)"
          >
            <component :is="option.icon" class="size-4" />
            {{ option.label }}
          </button>
        </div>
      </div>

      <!-- 按游戏的组件区：前置组件 / BepInEx / SF6 Slots Loader -->
      <div class="rounded-xl border border-border/70 bg-card/50">
        <div class="flex flex-wrap items-center gap-2 border-b border-border/60 px-5 py-3">
          <Download class="size-4 text-muted-foreground" />
          <span class="text-sm font-medium">游戏组件</span>
          <span class="text-xs text-muted-foreground">按游戏管理前置组件、运行环境与 Slots Loader</span>
          <div v-if="componentGame" class="relative ml-auto">
            <button
              class="flex min-w-44 items-center gap-1.5 rounded-md border border-border bg-background px-3 py-1.5 text-xs hover:bg-accent"
              @click.stop="componentGameMenuOpen = !componentGameMenuOpen"
            >
              <span class="min-w-0 flex-1 truncate text-left">{{ componentGame.displayName }}</span>
              <ChevronDown class="size-3 shrink-0 text-muted-foreground" />
            </button>
            <div
              v-if="componentGameMenuOpen"
              class="absolute right-0 top-full z-30 mt-1 max-h-72 w-64 overflow-y-auto rounded-md border border-border bg-card py-1 text-xs shadow-2xl"
              @click.stop
            >
              <button
                v-for="game in componentGames"
                :key="game.key"
                class="menu-item flex w-full items-center gap-2 px-2.5 py-1.5 text-left hover:bg-accent"
                :class="componentGame.key === game.key ? 'bg-accent/60' : ''"
                @click="selectComponentGame(game.key)"
              >
                <span class="min-w-0 flex-1 truncate">{{ game.displayName }}</span>
                <span class="shrink-0 font-mono text-[10px] text-muted-foreground">{{ game.key }}</span>
              </button>
            </div>
          </div>
        </div>
        <div v-if="componentGames.length === 0" class="px-5 py-4 text-xs text-muted-foreground">
          还没有已注册游戏；请先在下方「支持的游戏」中选择目录添加游戏。
        </div>
        <template v-else-if="componentGame">
          <!-- REFramework / FirstNatives -->
          <div class="px-5 py-4">
            <div class="flex flex-wrap items-center gap-2">
              <span class="text-sm font-medium">REFramework / FirstNatives</span>
              <span class="text-[11px] text-muted-foreground">{{ componentGame.displayName }}</span>
              <button
                class="ml-auto rounded border border-border px-2 py-1 text-[11px] hover:bg-accent disabled:opacity-40"
                :disabled="prereqBusy !== null"
                @click="checkPrerequisites(componentGame.key)"
              >
                {{ prereqBusy === 'check' ? '检查中…' : '检查更新' }}
              </button>
            </div>
            <div v-if="!selectedPrerequisite" class="mt-2 text-xs text-muted-foreground">读取状态中…</div>
            <div v-else class="mt-2">
              <div v-for="item in [selectedPrerequisite]" :key="item.gameKey">
                <div class="flex flex-wrap items-center gap-3">
                  <div class="min-w-0 flex-1">
                    <div class="text-[11px] text-muted-foreground">
                  <template v-if="!item.supported">没有可用的 stable REFramework 资产</template>
                  <template v-else>
                    REFramework
                    {{ item.installed ? (item.installedVersion ?? '已安装') : '未安装' }}
                    <template v-if="item.latestVersion">
                      · 最新 {{ item.latestVersion }}
                    </template>
                    <template v-if="item.updateAvailable"> · 可更新</template>
                    <template v-if="item.installed">
                      · 松散加载 {{ item.looseFileLoaderEnabled ? '已开启' : '未开启' }}
                    </template>
                  </template>
                  <span class="mx-1">·</span>
                  FirstNatives {{ item.firstNativesInstalled ? '已安装' : '未安装' }}
                  <template v-if="item.gameRunning">
                    <span class="mx-1">·</span>
                    <span class="text-primary">游戏运行中</span>
                  </template>
                </div>
              </div>
              <div class="ml-auto flex shrink-0 items-center gap-1.5">
                <button
                  v-if="item.canCleanup"
                  class="rounded border border-destructive/40 px-2 py-1 text-[11px] text-destructive hover:bg-destructive/10 disabled:opacity-40"
                  :disabled="prereqBusy !== null || item.gameRunning"
                  @click="askCleanup(item)"
                >
                  {{ prereqBusy === `${item.gameKey}:cleanup` ? '清理中…' : '清理' }}
                </button>
                <button
                  v-if="item.installed && !item.looseFileLoaderEnabled"
                  class="rounded border border-warning/50 px-2 py-1 text-[11px] text-warning hover:bg-warning/10 disabled:opacity-40"
                  :disabled="prereqBusy !== null || item.gameRunning"
                  @click="enableLooseLoader(item.gameKey)"
                >
                  {{ prereqBusy === `${item.gameKey}:loose` ? '开启中…' : '开启松散加载' }}
                </button>
                <button
                  class="rounded border border-border px-2 py-1 text-[11px] hover:bg-accent disabled:opacity-40"
                  :disabled="!item.supported || prereqBusy !== null || item.gameRunning"
                  @click="installPrerequisite(item.gameKey, 'reframework')"
                >
                  {{ prereqBusy === `${item.gameKey}:reframework` ? '安装中…' : item.updateAvailable ? '更新' : '安装' }}
                </button>
                <button
                  class="rounded border border-border px-2 py-1 text-[11px] hover:bg-accent disabled:opacity-40"
                  :disabled="prereqBusy !== null || item.gameRunning"
                  @click="installPrerequisite(item.gameKey, 'firstnatives')"
                >
                  {{ prereqBusy === `${item.gameKey}:firstnatives` ? '安装中…' : 'FirstNatives' }}
                </button>
              </div>
            </div>
              <div v-if="item.error" class="mt-1 text-[11px] text-destructive">{{ item.error }}</div>
              </div>
            </div>
            <div v-if="prereqProgress" class="mt-3">
              <Progress :value="prereqPercent === null ? 35 : prereqPercent" />
              <p class="mt-1 text-[11px] text-muted-foreground">{{ prereqText }}</p>
            </div>
            <div v-if="prereqNote" class="mt-2 text-[11px] text-primary">
              {{ prereqNote }}
            </div>
            <div v-if="prereqMessage" class="mt-2 text-[11px] text-destructive">
              {{ prereqMessage }}
            </div>
          </div>

          <!-- BepInEx 运行环境 -->
          <div v-if="selectedBepInEx" class="border-t border-border/60 px-5 py-4">
            <div class="flex flex-wrap items-center gap-2">
              <span class="text-sm font-medium">BepInEx 运行环境</span>
              <span class="text-[11px] text-muted-foreground">Unity / BepInEx 5</span>
              <button
                class="ml-auto rounded border border-border px-2 py-1 text-[11px] hover:bg-accent disabled:opacity-40"
                :disabled="bepInExBusy !== null"
                @click="checkBepInEx(componentGame.key)"
              >
                {{ bepInExBusy === 'check' ? '检查中…' : '检查更新' }}
              </button>
            </div>
            <div class="mt-2">
              <div v-for="item in [selectedBepInEx]" :key="item.gameKey">
                <div class="flex flex-wrap items-center gap-3">
                  <div class="min-w-0 flex-1">
                    <div class="text-[11px] text-muted-foreground">
                      <template v-if="!item.supported">该游戏没有标记 BepInEx 需求</template>
                      <template v-else>
                        BepInEx
                        {{ item.installed ? (item.installedVersion ?? '已安装') : '未安装' }}
                        <template v-if="item.latestVersion"> · 最新 {{ item.latestVersion }}</template>
                        <template v-if="item.updateAvailable"> · 可更新</template>
                        · plugins {{ item.pluginsDirectoryExists ? '已生成' : '首次运行后生成' }}
                      </template>
                      <template v-if="item.gameRunning">
                        <span class="mx-1">·</span>
                        <span class="text-primary">游戏运行中</span>
                      </template>
                    </div>
                  </div>
                  <div class="ml-auto flex shrink-0 flex-wrap items-center gap-1.5">
                    <button
                      v-if="item.supported && item.installed"
                      class="rounded border border-destructive/40 px-2 py-1 text-[11px] text-destructive hover:bg-destructive/10 disabled:opacity-40"
                      :disabled="bepInExBusy !== null || item.gameRunning"
                      @click="askBepInExCleanup(item)"
                    >
                      {{ bepInExBusy === `${item.gameKey}:cleanup` ? '清理中…' : '清理' }}
                    </button>
                    <button
                      class="rounded border border-border px-2 py-1 text-[11px] hover:bg-accent disabled:opacity-40"
                      :disabled="!item.supported || bepInExBusy !== null || item.gameRunning"
                      @click="installBepInEx(item.gameKey)"
                    >
                      {{
                        bepInExBusy === `${item.gameKey}:install`
                          ? '安装中…'
                          : item.updateAvailable
                            ? '更新'
                            : item.installed
                              ? '重装'
                              : '安装'
                      }}
                    </button>
                  </div>
                </div>
                <div v-if="item.error" class="mt-1 text-[11px] text-destructive">{{ item.error }}</div>
              </div>
            </div>
            <div v-if="bepInExProgress" class="mt-3">
              <Progress :value="bepInExPercent === null ? 35 : bepInExPercent" />
              <p class="mt-1 text-[11px] text-muted-foreground">{{ bepInExText }}</p>
            </div>
            <div v-if="bepInExNote" class="mt-2 text-[11px] text-primary">
              {{ bepInExNote }}
            </div>
            <div v-if="bepInExMessage" class="mt-2 text-[11px] text-destructive">
              {{ bepInExMessage }}
            </div>
          </div>

          <!-- SF6 Slots Loader -->
          <div v-if="isSelectedSf6" class="border-t border-border/60 px-5 py-4">
            <div class="flex flex-wrap items-center gap-2">
              <span class="text-sm font-medium">SF6 Slots Loader</span>
              <span class="text-[11px] text-muted-foreground">
                官方完整包 · 固定版本 {{ slotsLoader?.pinnedVersion ?? '1.42.0.1' }}
              </span>
              <button
                class="ml-auto rounded border border-border px-2 py-1 text-[11px] hover:bg-accent disabled:opacity-40"
                :disabled="slotsLoaderBusy !== null"
                @click="loadSlotsLoader"
              >
                刷新
              </button>
            </div>

            <div v-if="!slotsLoader" class="mt-2 text-xs text-muted-foreground">读取状态中…</div>
            <div v-else class="mt-2">
              <div class="flex flex-wrap items-center gap-3">
                <div class="min-w-0 flex-1">
                  <div class="text-[11px] text-muted-foreground">
                    Slots Loader {{ slotsLoader.installed ? (slotsLoader.installedVersion ?? '已安装') : '未安装' }}
                    · 固定版本 {{ slotsLoader.pinnedVersion }}
                    <template v-if="slotsLoader.updateAvailable"> · 可更新</template>
                    <template v-if="slotsLoader.modifiedFiles.length > 0">
                      · {{ slotsLoader.modifiedFiles.length }} 个文件被修改/缺失
                    </template>
                    <template v-if="!slotsLoader.reframeworkInstalled"> · 需要先安装 REFramework</template>
                    <template v-if="slotsLoader.gameRunning">
                      <span class="mx-1">·</span>
                      <span class="text-primary">游戏运行中</span>
                    </template>
                  </div>
                  <p class="mt-1 text-[11px] text-muted-foreground">
                    用于 SF6 额外服装槽位；卸载不会删除服装槽位和配置。
                  </p>
                </div>
                <div class="ml-auto flex shrink-0 flex-wrap items-center justify-end gap-1.5">
                  <button
                    v-if="slotsLoader.installed"
                    class="rounded border border-destructive/40 px-2 py-1 text-[11px] text-destructive hover:bg-destructive/10 disabled:opacity-40"
                    :disabled="slotsLoaderBusy !== null || slotsLoader.gameRunning"
                    @click="requestSlotsLoaderUninstall"
                  >
                    {{ slotsLoaderBusy === 'uninstall' ? '卸载中…' : '卸载' }}
                  </button>
                  <button
                    class="rounded border border-border px-2 py-1 text-[11px] hover:bg-accent disabled:opacity-40"
                    :disabled="slotsLoaderBusy !== null || slotsLoader.gameRunning"
                    @click="requestSlotsLoaderInstall()"
                  >
                    {{
                      slotsLoaderBusy === 'install'
                        ? '处理中…'
                        : slotsLoader.installed
                          ? slotsLoader.updateAvailable || slotsLoader.modifiedFiles.length > 0
                            ? '更新'
                            : '重装'
                          : '安装'
                    }}
                  </button>
                  <button
                    class="rounded border border-border px-2 py-1 text-[11px] hover:bg-accent disabled:opacity-40"
                    :disabled="slotsLoaderBusy !== null || slotsLoader.gameRunning"
                    @click="pickLocalSlotsZip"
                  >
                    本地 zip
                  </button>
                </div>
              </div>
            </div>

            <div v-if="slotsLoaderProgress" class="mt-3">
              <Progress :value="slotsLoaderPercent === null ? 35 : slotsLoaderPercent" />
              <p class="mt-1 text-[11px] text-muted-foreground">{{ slotsLoaderText }}</p>
            </div>
            <div v-if="slotsLoaderNote" class="mt-2 text-[11px] text-primary">
              {{ slotsLoaderNote }}
            </div>
            <div v-if="slotsLoaderMessage" class="mt-2 text-[11px] text-destructive">
              {{ slotsLoaderMessage }}
            </div>
          </div>
        </template>
      </div>

      <!-- 支持的游戏：可展开收起，避免把下面的设置挤到屏幕外 -->
      <div class="rounded-xl border border-border/70 bg-card/50">
        <button
          class="flex w-full items-center gap-2 px-5 py-3 text-left"
          @click="supportedExpanded = !supportedExpanded"
        >
          <Gamepad2 class="size-4 text-muted-foreground" />
          <span class="text-sm font-medium">支持的游戏</span>
          <span class="text-xs text-muted-foreground">
            {{ presets.length }} 个 · 已启用 {{ enabledPresetCount }} 个
          </span>
          <ChevronDown
            class="ml-auto size-4 text-muted-foreground transition-transform"
            :class="supportedExpanded ? 'rotate-180' : ''"
          />
        </button>

        <div v-show="supportedExpanded" class="divide-y divide-border/60 border-t border-border/70">
          <div v-for="preset in presets" :key="preset.id" class="flex items-center gap-3 px-5 py-3">
            <div class="flex size-8 items-center justify-center rounded-md bg-muted text-xs font-semibold">
              {{ preset.displayName.slice(0, 1) }}
            </div>

            <div class="min-w-0">
              <div class="flex items-center gap-2">
                <span class="truncate text-sm font-medium">{{ preset.displayName }}</span>
                <span class="rounded-full border border-border px-1.5 py-0.5 text-[11px] text-muted-foreground">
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
              :title="gameFor(preset) ? '启用后在左栏显示游戏入口；关闭只隐藏图标，注册和 mod 不受影响' : '启用后在左栏显示入口，未添加时仍可直接选择目录'"
            >
              启用
              <input
                type="checkbox"
                class="size-4 accent-[var(--primary)]"
                :checked="railVisible(preset)"
                @change="togglePinned(preset, !railVisible(preset))"
              />
            </label>
          </div>
        </div>
      </div>

      <!-- 关闭按钮行为 -->
      <div class="rounded-xl border border-border/70 bg-card/50 p-5">
        <div class="mb-2 flex items-center gap-2 text-sm font-medium">
          <X class="size-4 text-muted-foreground" />
          关闭按钮
        </div>
        <p class="text-xs text-muted-foreground">点窗口右上角关闭时的行为。</p>

        <div class="mt-3 space-y-2 text-xs">
          <label class="flex items-center gap-2">
            <input
              type="radio"
              class="size-4 accent-[var(--primary)]"
              :checked="closeToTray"
              @change="setCloseBehavior(true)"
            />
            最小化到托盘（任务栏按钮消失，单击托盘图标恢复）
          </label>
          <label class="flex items-center gap-2">
            <input
              type="radio"
              class="size-4 accent-[var(--primary)]"
              :checked="!closeToTray"
              @change="setCloseBehavior(false)"
            />
            直接关闭程序
          </label>
        </div>
      </div>

      <!-- Nexus 账号 -->
      <div class="rounded-xl border border-border/70 bg-card/50 p-5">
        <div class="mb-3 flex items-center gap-2 text-sm font-medium">
          <KeyRound class="size-4 text-muted-foreground" />
          Nexus 账号
          <span class="ml-auto text-xs" :class="nexusHasKey ? 'text-primary' : 'text-muted-foreground'">
            {{ nexusHasKey ? '已保存 API key' : '未保存' }}
          </span>
        </div>

        <p class="text-xs text-muted-foreground">
          在 nexusmods.com 的账号设置里生成个人 API key。只保存在本机（DPAPI 加密），不会上传。
        </p>

        <div class="mt-3 flex items-center gap-2">
          <input
            v-model="nexusKey"
            type="password"
            :placeholder="nexusHasKey ? '已保存；粘贴新 key 可替换' : '粘贴 API key'"
            class="w-80 rounded-md border border-border bg-background px-3 py-1.5 text-xs outline-none focus:ring-1 focus:ring-ring"
            autocomplete="off"
          />
          <button
            class="rounded-md bg-primary px-3 py-1.5 text-xs text-primary-foreground disabled:opacity-40"
            :disabled="nexusBusy"
            @click="saveNexusKey"
          >
            保存并校验
          </button>
          <button
            v-if="nexusHasKey"
            class="rounded-md border border-border px-3 py-1.5 text-xs hover:bg-accent disabled:opacity-40"
            :disabled="nexusBusy"
            @click="clearNexusKey"
          >
            清除
          </button>
        </div>

        <p v-if="nexusMessage" class="mt-2 text-xs text-muted-foreground">{{ nexusMessage }}</p>
      </div>

      <!-- nxm:// 链接 -->
      <div class="rounded-xl border border-border/70 bg-card/50 p-5">
        <div class="mb-3 flex items-center gap-2 text-sm font-medium">
          <Link2 class="size-4 text-muted-foreground" />
          Nexus 链接
          <span class="ml-auto text-xs" :class="protocol?.registered ? 'text-primary' : 'text-muted-foreground'">
            {{ protocol?.registered ? '已注册 nxm://' : '未注册' }}
          </span>
        </div>

        <p class="text-xs text-muted-foreground">
          注册后，Nexus 的「Mod manager download」会直接拉起本程序；已经在运行时复用当前窗口，不会开第二个。
        </p>

        <div class="mt-3 flex items-center gap-3">
          <input
            type="checkbox"
            class="size-4 accent-[var(--primary)]"
            :checked="!!protocol?.registered"
            :disabled="protocolBusy"
            @change="toggleProtocol"
          />
          <span class="text-xs">接管 nxm://（写入当前用户注册表，可随时取消）</span>
        </div>

        <p v-if="protocolError" class="mt-2 text-xs text-destructive">{{ protocolError }}</p>
      </div>

      <!-- 存储维护 -->
      <div class="rounded-xl border border-border/70 bg-card/50">
        <div class="flex items-center gap-2 border-b border-border/60 px-5 py-3">
          <HardDrive class="size-4 text-muted-foreground" />
          <span class="text-sm font-medium">存储维护</span>
          <span class="text-xs text-muted-foreground">data/backup</span>
          <button
            class="ml-auto rounded border border-border px-2 py-1 text-[11px] hover:bg-accent disabled:opacity-40"
            :disabled="backupBusy"
            @click="loadBackupStatus"
          >
            {{ backupBusy ? '处理中…' : '刷新' }}
          </button>
        </div>

        <div class="flex flex-wrap items-center gap-4 px-5 py-4">
          <div class="min-w-0 flex-1">
            <div class="text-sm">
              备份占用
              <span class="font-semibold">{{ backupStatus ? formatBytes(backupStatus.bytes) : '—' }}</span>
              <span class="text-xs text-muted-foreground">
                · {{ backupStatus?.fileCount ?? 0 }} 个文件
              </span>
            </div>
            <p class="mt-1 text-xs text-muted-foreground">
              备份用于还原被 mod 覆盖的原文件，卸载 mod 后应清理；不再被 manifest/journal 引用的部分可以安全删除。
            </p>
            <p class="mt-1 text-xs" :class="(backupStatus?.orphanBytes ?? 0) > 0 ? 'text-warning' : 'text-muted-foreground'">
              可清理 {{ backupStatus?.orphanCount ?? 0 }} 个 ·
              {{ formatBytes(backupStatus?.orphanBytes ?? 0) }}
            </p>
          </div>
          <button
            class="shrink-0 rounded-md border border-border px-3 py-1.5 text-xs hover:bg-accent disabled:opacity-40"
            :disabled="backupBusy || !backupStatus?.orphanCount"
            @click="backupConfirm = true"
          >
            {{ backupBusy ? '清理中…' : '清理未引用备份' }}
          </button>
        </div>

        <p v-if="backupNote" class="border-t border-border/60 px-5 py-2 text-[11px] text-primary">
          {{ backupNote }}
        </p>
        <p v-if="backupMessage" class="border-t border-border/60 px-5 py-2 text-[11px] text-destructive">
          {{ backupMessage }}
        </p>
      </div>

      <!-- 关于（含更新） -->
      <div class="rounded-xl border border-border/70 bg-card/50 p-5">
        <div class="mb-3 flex items-center gap-2 text-sm font-medium">
          <Info class="size-4 text-muted-foreground" />
          关于
        </div>

        <div class="flex items-center gap-3">
          <div class="flex size-11 items-center justify-center rounded-xl bg-primary text-sm font-bold text-primary-foreground">
            RR
          </div>
          <div class="min-w-0">
            <div class="text-sm font-semibold">RRModManager</div>
            <div class="truncate font-mono text-xs text-muted-foreground">{{ versionLine }}</div>
            <div class="text-xs text-muted-foreground">© 2026 RRModManager</div>
          </div>
        </div>

        <div class="my-4 h-px bg-border/70" />

        <div class="flex flex-wrap items-center gap-2">
          <button
            class="inline-flex items-center gap-1.5 rounded-md border border-border px-3 py-1.5 text-xs hover:bg-accent disabled:opacity-40"
            :disabled="checking || updateState.running"
            @click="checkUpdate"
          >
            <RefreshCw class="size-3.5" :class="checking ? 'animate-spin' : ''" />
            {{ checking ? '检查中…' : '检查更新' }}
          </button>

          <button
            v-if="update?.isNewer"
            class="inline-flex items-center gap-1.5 rounded-md bg-primary px-3 py-1.5 text-xs text-primary-foreground disabled:opacity-40"
            :disabled="!update.canSelfUpdate || updateState.running || !!updateState.appliedVersion"
            @click="applyUpdate"
          >
            <Download class="size-3.5" />
            {{ updateState.running ? '更新中…' : `更新到 ${update.latest}${updateSizeText}` }}
          </button>

          <button
            v-if="updateState.appliedVersion"
            class="inline-flex items-center gap-1.5 rounded-md bg-primary px-3 py-1.5 text-xs text-primary-foreground"
            @click="windowApi.restart()"
          >
            <RotateCw class="size-3.5" />
            重启生效
          </button>

          <span v-if="update && !update.isNewer" class="text-xs text-muted-foreground">已是最新版本。</span>
          <span v-else-if="update && !update.canSelfUpdate" class="text-xs text-primary">
            发现 {{ update.latest }}，当前是本地构建，无法自更新。
          </span>
        </div>

        <div v-if="updateState.running" class="mt-2">
          <Progress :value="updatePercent === null ? 35 : updatePercent" />
          <p class="mt-1 text-xs text-muted-foreground">{{ updateJobText || '准备中…' }}</p>
        </div>
        <p v-if="updateState.appliedVersion" class="mt-1 text-xs text-primary">
          已替换为 {{ updateState.appliedVersion }}，重启后生效。
        </p>
        <p v-if="updateErrorText" class="mt-2 text-xs text-destructive">{{ updateErrorText }}</p>

        <div class="my-4 h-px bg-border/70" />

        <div class="space-y-1">
          <div v-for="link in links" :key="link.label" class="flex items-center justify-between">
            <span class="text-xs text-muted-foreground">{{ link.label }}</span>
            <button class="text-xs text-primary hover:underline" @click="openExternal(link.url)">
              {{ link.action }} ↗
            </button>
          </div>
        </div>

        <div class="my-4 h-px bg-border/70" />

        <div class="text-xs font-medium text-muted-foreground">第三方组件</div>
        <ul class="mt-1.5 list-disc space-y-0.5 pl-4 text-[11px] text-muted-foreground/90">
          <li v-for="item in thirdParty" :key="item">{{ item }}</li>
        </ul>
      </div>

      <!-- 数据目录 -->
      <div class="rounded-xl border border-border/70 bg-card/50 p-5">
        <div class="mb-2 flex items-center gap-2 text-sm font-medium">
          <FolderTree class="size-4 text-muted-foreground" />
          数据目录
        </div>
        <p class="break-all font-mono text-xs text-muted-foreground">{{ info?.dataRoot ?? '—' }}</p>
        <p class="mt-2 text-xs text-muted-foreground">
          便携存储：数据放在程序目录下的 data/，不写用户目录。
        </p>
      </div>
    </div>

    <ConfirmDialog
      v-if="backupConfirm"
      title="清理未引用备份"
      :message="`将删除 ${backupStatus?.orphanCount ?? 0} 个不再被 manifest/journal 引用的备份，释放 ${formatBytes(backupStatus?.orphanBytes ?? 0)}。不会删除仍可用于还原的备份。`"
      confirm-label="清理"
      danger
      :error="backupMessage"
      @cancel="backupConfirm = false"
      @confirm="runBackupCleanup"
    />

    <ConfirmDialog
      v-if="slotsLoaderConfirm"
      :title="slotsConfirmTitle"
      :message="slotsConfirmMessage"
      :confirm-label="slotsConfirmLabel"
      :danger="slotsLoaderConfirm.kind === 'uninstall'"
      @cancel="slotsLoaderConfirm = null"
      @confirm="confirmSlotsAction"
    />

    <div
      v-if="cleanupTarget"
      class="fixed inset-0 z-[60] flex items-center justify-center bg-black/60 p-6"
      @click.self="cancelCleanup"
    >
      <div class="w-full max-w-md rounded-xl border border-border bg-card p-5 shadow-2xl">
        <h2 class="text-sm font-semibold">
          {{ cleanupStep === 1 ? `清理 ${cleanupGameName} 的 REFramework` : '再次确认清理' }}
        </h2>
        <p class="mt-2 whitespace-pre-wrap text-xs leading-relaxed text-muted-foreground">
          {{ cleanupMessage }}
        </p>
        <div class="mt-5 flex justify-end gap-2">
          <button class="rounded-md border border-border px-3 py-1.5 text-xs hover:bg-accent" @click="cancelCleanup">
            取消
          </button>
          <button
            class="rounded-md px-3 py-1.5 text-xs text-white"
            :class="cleanupStep === 1 ? 'bg-primary hover:bg-primary/90' : 'bg-destructive hover:bg-destructive/90'"
            @click="confirmCleanupStep"
          >
            {{ cleanupStep === 1 ? '继续' : '仍要清理' }}
          </button>
        </div>
      </div>
    </div>

    <div
      v-if="bepInExCleanupTarget"
      class="fixed inset-0 z-[60] flex items-center justify-center bg-black/60 p-6"
      @click.self="bepInExCleanupTarget = null"
    >
      <div class="w-full max-w-md rounded-xl border border-border bg-card p-5 shadow-2xl">
        <h2 class="text-sm font-semibold">清理 BepInEx</h2>
        <p class="mt-2 text-xs leading-relaxed text-muted-foreground">
          将删除 winhttp.dll、doorstop_config.ini、.doorstop_version 和 BepInEx/core/；
          <strong>保留 BepInEx/plugins、config、patchers</strong> 里的内容，重装后 mod 仍可使用。
        </p>
        <div class="mt-5 flex justify-end gap-2">
          <button class="rounded-md border border-border px-3 py-1.5 text-xs hover:bg-accent" @click="bepInExCleanupTarget = null">
            取消
          </button>
          <button
            class="rounded-md bg-destructive px-3 py-1.5 text-xs text-white hover:bg-destructive/90"
            @click="runBepInExCleanup(bepInExCleanupTarget)"
          >
            清理
          </button>
        </div>
      </div>
    </div>
  </section>
</template>
