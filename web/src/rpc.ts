import type { AppInfo, GameDefinition, OutfitSlotView, StagedMod, StatusReport } from './types'

export interface RpcNotification {
  method: string
  params: Record<string, unknown>
}

/**
 * 前端只依赖这个接口：
 * - 在 WebView2 里用宿主桥（postMessage JSON-RPC，含服务端推送的通知）
 * - 在浏览器里用 Mock（npm run dev 时不需要宿主）
 * 这样 UI 开发和宿主解耦，也方便以后接远程面板。
 */
export interface RpcClient {
  call<T>(method: string, params?: unknown): Promise<T>
  onNotification(listener: (notification: RpcNotification) => void): () => void
}

interface WebViewMessageEvent extends MessageEvent {
  data: unknown
}

interface WebViewHost {
  postMessage(message: unknown): void
  addEventListener(type: 'message', listener: (event: WebViewMessageEvent) => void): void
}

declare global {
  interface Window {
    chrome?: { webview?: WebViewHost }
    __rrmReady?: boolean
    __rrmError?: string | null
  }
}

class WebViewRpc implements RpcClient {
  private nextId = 1
  private readonly pending = new Map<number, { resolve: (value: unknown) => void; reject: (error: Error) => void }>()
  private readonly listeners = new Set<(notification: RpcNotification) => void>()

  constructor(private readonly host: WebViewHost) {
    host.addEventListener('message', (event) => {
      const message = event.data as {
        id?: number
        method?: string
        params?: Record<string, unknown>
        result?: unknown
        error?: { message: string }
      }

      if (typeof message?.method === 'string') {
        for (const listener of this.listeners) {
          listener({ method: message.method, params: message.params ?? {} })
        }
        return
      }

      if (typeof message?.id !== 'number') {
        return
      }

      const waiter = this.pending.get(message.id)
      if (!waiter) {
        return
      }

      this.pending.delete(message.id)
      if (message.error) {
        waiter.reject(new Error(message.error.message))
      } else {
        waiter.resolve(message.result)
      }
    })
  }

  call<T>(method: string, params?: unknown): Promise<T> {
    const id = this.nextId++
    return new Promise<T>((resolve, reject) => {
      this.pending.set(id, { resolve: resolve as (value: unknown) => void, reject })
      this.host.postMessage({ jsonrpc: '2.0', id, method, params })
    })
  }

  onNotification(listener: (notification: RpcNotification) => void): () => void {
    this.listeners.add(listener)
    return () => this.listeners.delete(listener)
  }
}

/** 浏览器里开发用：数据是假的，但形状与真实响应一致，写操作会有假的进度推送。 */
class MockRpc implements RpcClient {
  private readonly listeners = new Set<(notification: RpcNotification) => void>()
  private selection: string[] = ['hd-alice-317de5f0']
  private slotsLoaderInstalled = true
  private slots: OutfitSlotView[] = []

  private prerequisiteStatuses() {
    return [this.game, this.sf6Game].map((game) => ({
      gameKey: game.key,
      supported: true,
      required: game.requiresReframework,
      assetName: game.key === 'sf6' ? 'SF6.zip' : 'RE4.zip',
      installedVersion: 'v1.5.9.1',
      installed: true,
      latestVersion: 'v1.5.9.1',
      updateAvailable: false,
      firstNativesInstalled: false,
      firstNativesDownloadedAt: null,
      error: null,
      looseFileLoaderEnabled: true,
      gameRunning: false,
      canCleanup: true,
    }))
  }

  private readonly game: GameDefinition = {
    key: 're4',
    displayName: 'Resident Evil 4 Remake（示例）',
    gameDirectory: 'D:\\Steam\\steamapps\\common\\RESIDENT EVIL 4  BIOHAZARD RE4',
    mode: 'loose',
    managedPaths: ['natives', 'reframework', 'dinput8.dll'],
    presetId: 're4',
    requiresReframework: true,
    nexusDomain: 'residentevil42023',
  }

  private readonly sf6Game: GameDefinition = {
    key: 'sf6',
    displayName: 'Street Fighter 6（示例）',
    gameDirectory: 'D:\\Steam\\steamapps\\common\\Street Fighter 6',
    mode: 'pakMods',
    managedPaths: ['natives', 'reframework', 'pak_mods', '*.pak'],
    presetId: 'sf6',
    requiresReframework: false,
    nexusDomain: 'streetfighter6',
  }

  private readonly mods: StagedMod[] = [
    {
      id: 'hd-alice-317de5f0',
      gameKey: 'sf6',
      name: 'HD Alice',
      version: '1.2',
      author: 'alice',
      sourcePath: 'D:\\Downloads\\HD Alice.zip',
      rootPath: '.',
      installedAt: new Date().toISOString(),
      files: [{ path: 'natives/stm/product/model/esf/esf028/001/01/alice.mesh.230110883', sha256: 'x', size: 1024 }],
      fileCount: 1,
      characters: ['Mai'],
      totalBytes: 1024,
      warnings: [],
      bundleId: 'fluffy-demo',
      bundleName: 'Outfit Pack',
      variantName: 'HD Alice',
      description: '示例说明：高清 Alice 服装替换。',
      nexus: {
        version: '1.2',
        modId: '900001',
        gameDomain: 'residentevil42023',
        gameScopedId: '12345',
        name: 'HD Alice Retexture',
      },
    },
    {
      id: 'weapon-pack-77aa11bb',
      gameKey: 'sf6',
      name: 'Weapon Pack',
      version: '2.0',
      author: 'bob',
      sourcePath: 'D:\\Downloads\\Weapon Pack.7z',
      rootPath: 'Weapon Pack',
      installedAt: new Date().toISOString(),
      files: [
        { path: 'natives/stm/product/model/esf/esf009/001/01/weapon_a.mesh.230110883', sha256: 'y', size: 2048 },
        { path: 'natives/stm/product/model/esf/esf009/001/01/weapon_b.mesh.230110883', sha256: 'z', size: 4096 },
      ],
      fileCount: 2,
      characters: ['Cammy'],
      totalBytes: 6144,
      warnings: [],
      bundleId: 'fluffy-demo',
      bundleName: 'Outfit Pack',
      variantName: 'Weapon Pack',
      description: '示例说明：武器外观替换。',
    },
    {
      id: 'mai-alt-88cc99dd',
      gameKey: 'sf6',
      name: 'Mai Alternate',
      version: '1.4',
      author: 'carol',
      sourcePath: 'D:\\Downloads\\Mai Alternate.zip',
      rootPath: '.',
      installedAt: new Date(Date.now() - 86_400_000).toISOString(),
      files: [{ path: 'natives/stm/product/model/esf/esf028/001/01/alice.mesh.230110883', sha256: 'w', size: 1024 }],
      fileCount: 1,
      characters: ['Mai'],
      totalBytes: 1024,
      warnings: [],
      variantName: 'Mai Alternate',
      description: '示例说明：与 HD Alice 共享同一资源路径。',
    },
  ]

  onNotification(listener: (notification: RpcNotification) => void): () => void {
    this.listeners.add(listener)
    return () => this.listeners.delete(listener)
  }

  private emit(method: string, params: Record<string, unknown>) {
    for (const listener of this.listeners) {
      listener({ method, params })
    }
  }

  private delay(ms: number) {
    return new Promise((resolve) => setTimeout(resolve, ms))
  }

  private async simulateJob(jobId: string, method: string, params: Record<string, unknown>) {
    const stages =
      method === 'mods.import'
        ? [['extract', '解包'], ['analyze', '判定根目录'], ['commit', '写入库']]
        : method === 'mods.recognize'
          ? [['scan', '扫描'], ['commit', '整理库']]
          : method === 'slots.install'
            ? [['compose', '合成选项'], ['write', '写入槽位']]
            : method === 'slots.loader.install'
              ? [['download', '下载'], ['extract', '解包'], ['install', '安装']]
              : method === 'purge.run'
                ? [['remove', '删除'], ['commit', '更新 manifest']]
                : [['write', '写入'], ['write', '写入'], ['write', '写入'], ['commit', '写入 manifest']]

    for (const [stage, label] of stages) {
      await this.delay(350)
      this.emit('job.progress', {
        jobId,
        operation: method.startsWith('purge') ? 'purge' : method.startsWith('deploy') ? 'deploy' : method.startsWith('slots') ? 'slots' : 'import',
        stage,
        current: 1,
        total: stages.length,
        message: label,
      })
    }

    let result: unknown
    if (method === 'mods.import') {
      result = { id: 'mock-imported-0001', name: 'Mock Imported', files: 3 }
    } else if (method === 'mods.recognize') {
      result = { scanned: 0, imported: 0, removed: 0, failed: [] }
    } else if (method === 'purge.run') {
      result = { removed: 3, restored: 0, preserved: [], slotsRemoved: [], slotsPreserved: [], slotWarnings: [] }
    } else if (method === 'slots.install') {
      const now = new Date().toISOString()
      const character = String(params.character ?? 'Mai')
      const name = String(params.outfitName ?? 'Mock Outfit')
      const slot: OutfitSlotView = {
        id: `slot-mock-${Date.now()}`,
        character,
        characterCode: 'esf028',
        name,
        relativeSource: `${character}/${name}`,
        sourceKind: String(params.sourceKind ?? 'mod'),
        sourceId: String(params.sourceId ?? ''),
        sourceName: name,
        optionNames: [name],
        installedAt: now,
        updatedAt: now,
        fileCount: 2,
        totalBytes: 2048,
        state: 'pendingRestart',
        loaderLabel: null,
        warnings: [],
      }
      this.slots = [...this.slots.filter((item) => item.relativeSource !== slot.relativeSource), slot]
      result = { slot, updated: false, warnings: [], filesWritten: 2 }
    } else if (method === 'slots.loader.install') {
      this.slotsLoaderInstalled = true
      result = {
        installed: true,
        needsConfirmation: false,
        conflicts: [],
        version: '1.42.0.1',
        filesWritten: 5,
        backupDirectory: null,
      }
    } else if (method === 'prereq.check') {
      const gameKey = typeof params.gameKey === 'string' ? params.gameKey : null
      result = this.prerequisiteStatuses().filter((item) => !gameKey || item.gameKey === gameKey)
    } else if (method === 'bepinex.check') {
      result = []
    } else {
      result = { written: 3, removed: 0, restored: 0 }
    }

    this.emit('job.done', { jobId, result })
  }

  async call<T>(method: string, params?: Record<string, unknown>): Promise<T> {
    await this.delay(80)

    switch (method) {
      case 'app.info':
        return {
          version: '0.2.0-dev',
          distribution: 'dev',
          dataRoot: 'C:\\Tools\\RRModManager\\data',
          presets: [
            { id: 're4', displayName: 'Resident Evil 4 Remake', mode: 'loose', nexusDomain: 'residentevil42023' },
            { id: 'tk8', displayName: 'Tekken 8', mode: 'pakMods', nexusDomain: 'tekken8' },
          ],
        } satisfies AppInfo as T
      case 'games.list':
        return [this.game, this.sf6Game] as T
      case 'games.icons':
        return {} as T
      case 'games.setDirectory': {
        this.game.gameDirectory = String(params?.directory ?? '')
        this.game.directoryMissing = false
        return this.game as T
      }
      case 'games.presets':
        return [
          { id: 'sf6', displayName: 'Street Fighter 6', mode: 'pakMods', nexusDomain: 'streetfighter6', registered: false, pinned: true },
          { id: 're4', displayName: 'Resident Evil 4 Remake', mode: 'loose', nexusDomain: 'residentevil42023', registered: true, pinned: false },
        ] as T
      case 'games.register':
        return this.game as T
      case 'games.setPinned':
        return { presetId: params?.presetId, pinned: params?.pinned } as T
      case 'games.setRailVisible':
        return { gameKey: params?.gameKey, visible: params?.visible } as T
      case 'games.remove':
        return { gameKey: params?.gameKey } as T
      case 'backup.status':
        return { fileCount: 0, bytes: 0, orphanCount: 0, orphanBytes: 0 } as T
      case 'backup.cleanup':
        return { removedFiles: 0, removedBytes: 0 } as T
      case 'mods.list':
        return this.mods.map((mod) => ({
          ...mod,
          enabled: this.selection.includes(mod.id),
          order: this.selection.indexOf(mod.id),
        })) as T
      case 'selection.get':
        return { gameKey: 're4', modIds: this.selection } as T
      case 'mods.enable': {
        const modId = String(params?.modId)
        if (params?.enabled === false) {
          this.selection = this.selection.filter((id) => id !== modId)
        } else if (!this.selection.includes(modId)) {
          this.selection = [...this.selection, modId]
        }
        return { modId, enabled: params?.enabled !== false } as T
      }
      case 'mods.enableMany': {
        const enable = Array.isArray(params?.enable) ? (params.enable as string[]) : []
        const disable = Array.isArray(params?.disable) ? (params.disable as string[]) : []
        this.selection = this.selection.filter((id) => !disable.includes(id))
        for (const modId of enable) {
          if (!this.selection.includes(modId)) {
            this.selection = [...this.selection, modId]
          }
        }
        return { enabled: enable, disabled: disable } as T
      }
      case 'mods.move': {
        const modId = String(params?.modId)
        const index = this.selection.indexOf(modId)
        const target = index + (params?.direction === 'down' ? 1 : -1)
        if (index >= 0 && target >= 0 && target < this.selection.length) {
          const next = [...this.selection]
          ;[next[index], next[target]] = [next[target], next[index]]
          this.selection = next
          return { moved: true } as T
        }
        return { moved: false } as T
      }
      case 'mods.rename': {
        const modId = String(params?.modId)
        const mod = this.mods.find((item) => item.id === modId)
        const name = String(params?.name ?? '').trim()
        if (!mod || !name) {
          throw new Error('mod 名称不能为空')
        }
        mod.name = name
        return { id: mod.id, name } as T
      }
      case 'mods.delete': {
        const modId = String(params?.modId)
        const index = this.mods.findIndex((item) => item.id === modId)
        if (index < 0) {
          throw new Error('staging 库里没有这个 mod')
        }
        this.mods.splice(index, 1)
        this.selection = this.selection.filter((id) => id !== modId)
        return { modId } as T
      }
      case 'mods.renameBundle': {
        const bundleId = String(params?.bundleId)
        const name = String(params?.name ?? '').trim()
        const members = this.mods.filter((mod) => mod.bundleId === bundleId)
        if (!bundleId || !name || members.length === 0) {
          throw new Error('合集名称不能为空')
        }
        for (const member of members) {
          member.name = name
          member.bundleName = name
        }
        return { bundleId, name, count: members.length } as T
      }
      case 'mods.deleteBundle': {
        const bundleId = String(params?.bundleId)
        const members = this.mods.filter((mod) => mod.bundleId === bundleId)
        for (const member of members) {
          const index = this.mods.indexOf(member)
          if (index >= 0) {
            this.mods.splice(index, 1)
          }
          this.selection = this.selection.filter((id) => id !== member.id)
        }
        return { bundleId } as T
      }
      case 'mods.preview':
        return { preview: null } as T
      case 'text.translate':
        return { text: `[译] ${String(params?.text ?? '')}` } as T
      case 'text.cachedTranslation':
        return { title: null, description: null } as T
      case 'fluffy.scan':
        return {
          candidates: [
            { key: 'Variant A', name: 'Variant A', version: '1.0', author: 'alice', description: '变体 A', hasPreview: false, fileCount: 1, totalBytes: 1024 },
            { key: 'Variant B', name: 'Variant B', version: '1.0', author: 'alice', description: '变体 B', hasPreview: false, fileCount: 1, totalBytes: 2048 },
          ],
        } as T
      case 'fluffy.import':
        return { imported: [] } as T
      case 'file.pickArchive':
        return 'C:\\fakepath\\demo-mod.zip' as T
      case 'file.pickFolder':
        return 'C:\\fakepath\\demo-mod' as T
      case 'mods.conflicts':
        return [
          {
            path: 'natives/stm/product/model/esf/esf028/001/01/alice.mesh.230110883',
            modIds: ['hd-alice-317de5f0', 'mai-alt-88cc99dd'],
          },
        ] as T
      case 'slots.status':
        return {
          loader: {
            installed: this.slotsLoaderInstalled,
            installedVersion: this.slotsLoaderInstalled ? '1.42.0.1' : null,
            pinnedVersion: '1.42.0.1',
            packageName: 'SF6_SlotsLoader_v1.42.0.zip',
            packageSize: 7195748,
            sha256: '601308a195d738b943482dd9254cf1820fdc01fd6c8b7d582598ef67666c8cb6',
            updateAvailable: false,
            gameRunning: false,
            reframeworkInstalled: true,
            modifiedFiles: [],
          },
          slots: this.slots,
        } as T
      case 'slots.inspect': {
        const ids = Array.isArray(params?.sourceModIds) ? (params.sourceModIds as string[]) : []
        const mod = this.mods.find((item) => item.id === ids[0]) ?? this.mods[0]
        return {
          defaultName: mod?.variantName ?? mod?.name ?? 'Mock Outfit',
          characters: [{
            character: 'Mai',
            characterCode: 'esf028',
            fileCount: mod?.fileCount ?? mod?.files?.length ?? 1,
          }],
          warnings: [],
        } as T
      }
      case 'slots.uninstall': {
        const slotId = String(params?.slotId ?? '')
        this.slots = this.slots.filter((slot) => slot.id !== slotId)
        return { slotId, removed: true, removedFiles: [] } as T
      }
      case 'slots.loader.uninstall':
        this.slotsLoaderInstalled = false
        return { removedFiles: [], preservedFiles: [] } as T
      case 'jobs.run': {
        const jobId = `mock-${Date.now()}`
        void this.simulateJob(
          jobId,
          String(params?.method),
          (params?.params ?? {}) as Record<string, unknown>,
        )
        return { jobId } as T
      }
      case 'plan.get':
        return {
          writes: this.selection.length
            ? [{ path: 'natives/STM/alice.pfb.16', modId: this.selection[0], kind: 'Update' }]
            : [],
          removes: [],
          restores: [],
          conflicts: [],
          problems: [],
          notes: [],
          isNoOp: false,
          hasBlockers: false,
        } as T
      case 'status.get':
        return {
          game: this.game,
          enabledMods: this.selection.length,
          totalTracked: 3,
          missing: 0,
          modified: 1,
          files: [
            { path: 'natives/STM/alice.pfb.16', modId: this.mods[0].id, state: 'ok' },
            { path: 'natives/STM/weapon/a.pfb.16', modId: this.mods[1].id, state: 'ok' },
            { path: 'natives/STM/weapon/b.pfb.16', modId: this.mods[1].id, state: 'modified' },
          ],
          pendingTransaction: false,
          deployedAt: new Date().toISOString(),
        } satisfies StatusReport as T
      case 'window.state':
        return { maximized: false } as T
      case 'window.minimize':
      case 'window.close':
      case 'window.drag':
        return null as T
      case 'window.toggleMaximize':
        return { maximized: false } as T
      case 'window.restart':
        return null as T
      case 'shell.openUrl':
        return null as T
      case 'update.check':
        return {
          current: '0.2.0',
          latest: '0.2.1',
          isNewer: true,
          tagName: 'v0.2.1',
          releaseUrl: 'https://example.invalid/releases/tag/v0.2.1',
          notes: 'mock release notes',
          distribution: 'ui-dev',
          canSelfUpdate: false,
          packageSize: 2320680,
        } as T
      case 'update.apply':
        return { updated: false, version: '0.2.0', filesWritten: 0, cleanupTarget: '' } as T
      case 'protocol.status':
      case 'protocol.set':
        return {
          registered: false,
          command: '"C:\\Tools\\RRModManager\\RRModManager.exe" --nxm "%1"',
        } as T
      case 'nexus.status':
        return { hasKey: false } as T
      case 'nexus.saveKey':
        return { hasKey: true, valid: true, message: null } as T
      case 'nexus.clearKey':
        return { hasKey: false, valid: null, message: null } as T
      case 'ui.settings.get':
        return { closeToTray: false } as T
      case 'window.setCloseBehavior':
        return { closeToTray: Boolean(params?.closeToTray) } as T
      case 'downloads.list':
      case 'downloads.clear':
      case 'downloads.cancel':
      case 'downloads.pause':
      case 'downloads.resume':
        return { items: [] } as T
      case 'shell.openPath':
      case 'shell.openModFiles':
      case 'shell.openDownloads':
      case 'shell.openGameFolder':
      case 'shell.openModPage':
      case 'shell.openNexusSearch':
        return null as T
      case 'steam.detect':
        return { found: false, appId: null, name: null, hasIcon: false } as T
      case 'prereq.list':
        return this.prerequisiteStatuses() as T
      case 'bepinex.list':
        return [] as T
      default:
        throw new Error(`Mock 未实现方法: ${method}`)
    }
  }
}

export const rpc: RpcClient =
  typeof window !== 'undefined' && window.chrome?.webview
    ? new WebViewRpc(window.chrome.webview)
    : new MockRpc()

/** 窗口控制是宿主能力，单独收口，业务代码不直接碰 window.chrome。 */
export const windowApi = {
  minimize: () => rpc.call<null>('window.minimize'),
  toggleMaximize: () => rpc.call<{ maximized: boolean }>('window.toggleMaximize'),
  close: () => rpc.call<null>('window.close'),
  drag: () => rpc.call<null>('window.drag'),
  state: () => rpc.call<{ maximized: boolean }>('window.state'),
  restart: () => rpc.call<null>('window.restart'),
}

/** 外链一律交给宿主用系统浏览器打开（只允许 http/https）。 */
export function openExternal(url: string) {
  void rpc.call<null>('shell.openUrl', { url })
}
