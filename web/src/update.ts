import { reactive } from 'vue'
import { runJob, type JobProgress } from './jobs'

/**
 * 自更新任务状态放在模块级：设置页切走会被销毁，但后台任务继续跑。
 * 回到设置页时仍能显示同一进度，并用 running 阻止重复点击触发第二次替换。
 */
export const updateState = reactive({
  running: false,
  job: null as JobProgress | null,
  appliedVersion: null as string | null,
  error: null as string | null,
})

export async function applyUpdate(): Promise<void> {
  if (updateState.running) {
    return
  }

  updateState.running = true
  updateState.error = null
  updateState.appliedVersion = null
  try {
    const result = await runJob<{ updated: boolean; version: string }>(
      'update.apply',
      {},
      (progress) => {
        updateState.job = progress
      },
    )
    if (result.updated) {
      updateState.appliedVersion = result.version
    }
  } catch (caught) {
    updateState.error = caught instanceof Error ? caught.message : String(caught)
  } finally {
    updateState.running = false
    updateState.job = null
  }
}
