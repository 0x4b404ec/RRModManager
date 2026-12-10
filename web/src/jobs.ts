import { rpc, type RpcNotification } from './rpc'

export interface JobProgress {
  operation: string
  stage: string
  current?: number | null
  total?: number | null
  message?: string | null
}

interface Waiter {
  onProgress?: (progress: JobProgress) => void
  resolve: (value: unknown) => void
  reject: (error: Error) => void
}

const waiters = new Map<string, Waiter>()
const buffered: RpcNotification[] = []

rpc.onNotification((notification) => {
  if (notification.method !== 'job.progress' && notification.method !== 'job.done') {
    return
  }

  const jobId = String(notification.params.jobId ?? '')
  const waiter = waiters.get(jobId)
  if (!waiter) {
    // 宿主可能比 JS 先拿到 jobId：先缓存，注册后再补发。
    buffered.push(notification)
    return
  }

  dispatch(waiter, notification)
})

function dispatch(waiter: Waiter, notification: RpcNotification) {
  if (notification.method === 'job.progress') {
    waiter.onProgress?.(notification.params as unknown as JobProgress)
    return
  }

  const jobId = String(notification.params.jobId ?? '')
  waiters.delete(jobId)
  const error = notification.params.error as { message?: string } | undefined
  if (error) {
    waiter.reject(new Error(error.message ?? '后台任务失败'))
  } else {
    waiter.resolve(notification.params.result)
  }
}

/**
 * 把写操作交给宿主的后台任务：返回 jobId，进度/结果通过通知回来。
 * 这样 UI 不会在部署几千个文件时卡住。
 */
export function runJob<T>(
  method: string,
  params: Record<string, unknown>,
  onProgress?: (progress: JobProgress) => void,
): Promise<T> {
  return new Promise<T>((resolve, reject) => {
    void (async () => {
      const { jobId } = await rpc.call<{ jobId: string }>('jobs.run', { method, params })
      const waiter: Waiter = { onProgress, resolve: resolve as (value: unknown) => void, reject }
      waiters.set(jobId, waiter)

      // 补发早到的通知
      for (let index = buffered.length - 1; index >= 0; index--) {
        const notification = buffered[index]
        if (String(notification.params.jobId ?? '') === jobId) {
          buffered.splice(index, 1)
          dispatch(waiter, notification)
        }
      }
    })().catch(reject)
  })
}
