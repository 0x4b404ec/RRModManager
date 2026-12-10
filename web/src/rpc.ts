import type { AppInfo, GameDefinition, StagedMod, StatusReport } from './types'

/**
 * 前端只依赖这个接口：
 * - 在 WebView2 里用宿主桥（postMessage JSON-RPC）
 * - 在浏览器里用 Mock（npm run dev 时不需要宿主）
 * 这样 UI 开发和宿主解耦，也方便以后接远程面板。
 */
export interface RpcClient {
  call<T>(method: string, params?: unknown): Promise<T>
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

  constructor(private readonly host: WebViewHost) {
    host.addEventListener('message', (event) => {
      const message = event.data as { id?: number; result?: unknown; error?: { message: string } }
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
}

/** 浏览器里开发用：数据是假的，但形状与真实响应一致。 */
class MockRpc implements RpcClient {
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

  private readonly mods: StagedMod[] = [
    {
      id: 'hd-alice-317de5f0',
      name: 'HD Alice',
      version: '1.2',
      author: 'alice',
      sourcePath: 'D:\\Downloads\\HD Alice.zip',
      rootPath: '.',
      installedAt: new Date().toISOString(),
      files: [{ path: 'natives/STM/alice.pfb.16', sha256: 'x', size: 1024 }],
      warnings: [],
    },
    {
      id: 'weapon-pack-77aa11bb',
      name: 'Weapon Pack',
      version: '2.0',
      author: 'bob',
      sourcePath: 'D:\\Downloads\\Weapon Pack.7z',
      rootPath: 'Weapon Pack',
      installedAt: new Date().toISOString(),
      files: [
        { path: 'natives/STM/weapon/a.pfb.16', sha256: 'y', size: 2048 },
        { path: 'natives/STM/weapon/b.pfb.16', sha256: 'z', size: 4096 },
      ],
      warnings: [],
    },
  ]

  async call<T>(method: string): Promise<T> {
    await new Promise((resolve) => setTimeout(resolve, 120))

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
        return [this.game] as T
      case 'mods.list':
        return this.mods as T
      case 'status.get':
        return {
          game: this.game,
          enabledMods: 1,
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
}
