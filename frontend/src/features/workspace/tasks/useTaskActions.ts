import { STATUS_LABELS, STATUS_ORDER } from '../data/constants'
import { taskLabel } from './taskNames'
import { useToast } from '../composables/useToast'
import type { Task, TaskStatus } from '../types'
import type { ActionResult } from '../groups/useGroups'
import {
  moveTask,
  moveTaskRemote,
  remoteTasks,
  restore,
  restoreRemote,
  saveTaskStatus,
  snapshot,
  tasks,
  type MoveTarget,
} from './taskStore'

/** Thao tác thay đổi công việc kèm thông báo và nút "Hoàn tác". */
export function useTaskActions() {
  const toast = useToast()

  /**
   * Chụp lại toàn bộ trước khi đổi (thứ tự trong cột cũng thay đổi theo),
   * chạy thay đổi, rồi hiện thông báo có nút Hoàn tác.
   */
  function undoable(message: string, mutate: () => boolean | void): boolean {
    if (remoteTasks.value) {
      toast.show('Hãy dùng thao tác đồng bộ của công việc nhóm.', 'info')
      return false
    }
    const saved = snapshot(tasks.value.map((t) => t.id))
    if (mutate() === false) return false
    toast.show(message, 'success', {
      label: 'Hoàn tác',
      run: () => {
        restore(saved)
        toast.show('Đã hoàn tác.', 'info')
      },
    })
    return true
  }

  async function undoableAsync<T>(
    message: string,
    targetIds: string[],
    mutate: () => Promise<ActionResult<T>>,
  ): Promise<ActionResult<T>> {
    const saved = snapshot(targetIds)
    const result = await mutate()
    if (!result.ok) {
      toast.show(result.error, 'error')
      return result
    }
    toast.show(message, 'success', {
      label: 'Hoàn tác',
      run: () => {
        void restoreRemote(saved).then((r) => {
          toast.show(r.ok ? 'Đã hoàn tác.' : r.error, r.ok ? 'info' : 'error')
        })
      },
    })
    return result
  }

  async function changeStatus(task: Task, status: TaskStatus): Promise<void> {
    if (task.status === status) return
    if (remoteTasks.value) {
      await undoableAsync(
        `Đã chuyển ${taskLabel(task)} sang ${STATUS_LABELS[status]}.`,
        [task.id],
        () => saveTaskStatus(task, status),
      )
      return
    }
    undoable(`Đã chuyển ${taskLabel(task)} sang ${STATUS_LABELS[status]}.`, () => moveTask(task.id, { status }).ok)
  }

  /** Kéo thả: đổi trạng thái/làn/vị trí. Chỉ báo khi có thay đổi trạng thái hoặc làn. */
  function drop(task: Task, target: MoveTarget, laneChanged: boolean): void {
    const statusChanged = !!target.status && target.status !== task.status
    if (remoteTasks.value) {
      if (!statusChanged && !laneChanged) {
        void moveTaskRemote(task.id, target).then((r) => {
          if (!r.ok) toast.show(r.error, 'error')
        })
        return
      }
      const where = statusChanged ? `sang ${STATUS_LABELS[target.status!]}` : 'sang làn mới'
      void undoableAsync(
        `Đã chuyển ${taskLabel(task)} ${where}.`,
        [task.id],
        () => moveTaskRemote(task.id, target),
      )
      return
    }
    if (!statusChanged && !laneChanged) {
      moveTask(task.id, target)
      return
    }
    const where = statusChanged ? `sang ${STATUS_LABELS[target.status!]}` : 'sang làn mới'
    undoable(`Đã chuyển ${taskLabel(task)} ${where}.`, () => moveTask(task.id, target).ok)
  }

  /** Alt + ←/→ trên thẻ: lùi / tiến một cột. */
  async function shift(task: Task, dir: -1 | 1): Promise<void> {
    const next = STATUS_ORDER[STATUS_ORDER.indexOf(task.status) + dir]
    if (next) await changeStatus(task, next)
  }

  return { undoable, undoableAsync, changeStatus, drop, shift }
}
