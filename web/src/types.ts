export type DeploymentMode = 'loose' | 'pakMods' | 'plugins' | 'basic'
export type ThemeMode = 'system' | 'light' | 'dark'

export interface GameDefinition {
  key: string
  displayName: string
  gameDirectory: string
  mode: DeploymentMode
  managedPaths: string[]
  presetId?: string | null
  requiresReframework: boolean
  nexusDomain?: string | null
  steamAppId?: string | null
  directoryMissing?: boolean
  hiddenInRail?: boolean
  reframeworkMissing?: boolean
  looseFileLoaderDisabled?: boolean
  requiresBepInEx?: boolean
  bepInExInstalled?: boolean
  bepInExMissing?: boolean
}

export interface BepInExStatus {
  gameKey: string
  supported: boolean
  installed: boolean
  installedVersion?: string | null
  latestVersion?: string | null
  updateAvailable: boolean
  pluginsDirectoryExists: boolean
  gameRunning: boolean
  error?: string | null
}

export interface StagedFile {
  path: string
  sha256: string
  size: number
}

export interface StagedMod {
  id: string
  gameKey?: string
  name: string
  version?: string | null
  author?: string | null
  sourcePath: string
  rootPath: string
  installedAt: string
  /** mods.list 只下发汇总字段，不再携带完整文件清单；Mock/旧数据可能仍带 files。 */
  files?: StagedFile[]
  fileCount?: number
  /** SF6 按文件路径 esfNNN 推断的角色名（后端计算）。 */
  characters?: string[]
  totalBytes?: number
  packagePath?: string | null
  packageBytes?: number | null
  warnings: string[]
  nexus?: {
    version: string
    modId: string
    gameDomain?: string
    gameScopedId?: string | null
    name?: string | null
  } | null
  bundleId?: string | null
  bundleName?: string | null
  bundleVersion?: string | null
  variantName?: string | null
  description?: string | null
  category?: string | null
  previewFile?: string | null
  addonFor?: string | null
  isDummy?: boolean
  enabled?: boolean
}

export interface PlanProblem {
  kind: string
  path: string
  modId: string
  message: string
}

export interface PlanConflict {
  path: string
  winnerModId: string
  loserModIds: string[]
}

export interface DeployPlanView {
  writes: Array<{ path: string; modId: string; kind: string }>
  removes: string[]
  restores: string[]
  conflicts: PlanConflict[]
  problems: PlanProblem[]
  notes: string[]
  isNoOp: boolean
  hasBlockers: boolean
  manifestChanged: boolean
}

export type TrackedFileState = 'ok' | 'missing' | 'modified'

export interface TrackedFile {
  path: string
  modId: string
  state: TrackedFileState
}

export interface StatusReport {
  game: GameDefinition
  enabledMods: number
  totalTracked: number
  missing: number
  modified: number
  files: TrackedFile[]
  pendingTransaction: boolean
  deployedAt?: string | null
  warnings?: string[]
}

export interface PrerequisiteStatus {
  gameKey: string
  supported: boolean
  required: boolean
  assetName?: string | null
  installedVersion?: string | null
  installed: boolean
  latestVersion?: string | null
  updateAvailable: boolean
  firstNativesInstalled: boolean
  firstNativesDownloadedAt?: string | null
  error?: string | null
  looseFileLoaderEnabled: boolean
  gameRunning: boolean
  canCleanup: boolean
}

export type OutfitSlotState = 'loaded' | 'pendingRestart' | 'notInLastResult' | 'modified'

export interface SlotsLoaderStatus {
  installed: boolean
  installedVersion?: string | null
  pinnedVersion: string
  packageName: string
  packageSize: number
  sha256: string
  updateAvailable: boolean
  gameRunning: boolean
  reframeworkInstalled: boolean
  modifiedFiles: string[]
}

export interface OutfitSlotView {
  id: string
  character: string
  characterCode: string
  name: string
  relativeSource: string
  sourceKind: 'mod' | 'bundle' | string
  sourceId: string
  sourceName: string
  optionNames: string[]
  installedAt: string
  updatedAt: string
  fileCount: number
  totalBytes: number
  state: OutfitSlotState
  loaderLabel?: string | null
  warnings: string[]
}

export interface SlotsStatusReport {
  loader: SlotsLoaderStatus
  slots: OutfitSlotView[]
}

export interface SlotCharacterOption {
  character: string
  characterCode: string
  fileCount: number
}

export interface SlotInspectionResult {
  defaultName: string
  characters: SlotCharacterOption[]
  warnings: string[]
}

export interface SlotInstallResult {
  slot: OutfitSlotView
  updated: boolean
  warnings: string[]
  filesWritten: number
}

export interface SlotUninstallResult {
  slotId: string
  removed: boolean
  removedFiles: string[]
}

export interface SlotsLoaderInstallResult {
  installed: boolean
  needsConfirmation: boolean
  conflicts: string[]
  version?: string | null
  filesWritten: number
  backupDirectory?: string | null
}

export interface SlotsLoaderUninstallResult {
  removedFiles: string[]
  preservedFiles: string[]
}

export interface AppInfo {
  version: string
  distribution: string
  commit?: string | null
  dataRoot: string
  presets: Array<{ id: string; displayName: string; mode: string; nexusDomain?: string | null }>
}

export interface PresetInfo {
  id: string
  displayName: string
  mode: string
  nexusDomain?: string | null
  registered: boolean
  pinned: boolean
}

export interface DownloadItem {
  id: string
  label: string
  gameKey: string
  status: 'queued' | 'running' | 'paused' | 'done' | 'failed' | 'cancelled'
  received: number
  total?: number | null
  error?: string | null
  note?: string | null
  version?: string | null
  savedArchive?: string | null
}

/** Fluffy 库扫描出的候选 mod（目录根上有 modinfo.ini）。 */
export interface FluffyCandidate {
  key: string
  name: string
  version?: string | null
  author?: string | null
  description?: string | null
  hasPreview?: boolean
  addonFor?: string | null
  isDummy?: boolean
  fileCount: number
  totalBytes: number
}
