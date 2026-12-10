export type DeploymentMode = 'loose' | 'pakMods' | 'basic'

export interface GameDefinition {
  key: string
  displayName: string
  gameDirectory: string
  mode: DeploymentMode
  managedPaths: string[]
  presetId?: string | null
  requiresReframework: boolean
  nexusDomain?: string | null
}

export interface StagedFile {
  path: string
  sha256: string
  size: number
}

export interface StagedMod {
  id: string
  name: string
  version?: string | null
  author?: string | null
  sourcePath: string
  rootPath: string
  installedAt: string
  files: StagedFile[]
  warnings: string[]
  nexus?: { version: string; modId: string } | null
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
}

export interface AppInfo {
  version: string
  distribution: string
  dataRoot: string
  presets: Array<{ id: string; displayName: string; mode: string; nexusDomain?: string | null }>
}
