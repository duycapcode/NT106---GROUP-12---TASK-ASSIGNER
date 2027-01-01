import { computed, reactive, ref, watch } from 'vue'
import { useAuth } from '@/features/auth/composables/useAuth'
import { ApiError } from '@/features/auth/services/api'
import { chatRealtime } from '@/services/ChatRealtimeService'
import {
  deleteProjectTask,
  deleteTaskSubtask,
  getProjectTasks,
  patchTaskStatus,
  patchTaskSubtask,
  postApproveTask,
  postBulkTasks,
  postDuplicateTask,
  postProjectTask,
  postRequestChangesTask,
  postShareTask,
  postTaskComment,
  postTaskSubtask,
  putProjectTask,
  type BulkTaskActionBody,
  type ServerTask,
  type ShareTaskResult,
  type UpdateProjectTask,
} from '@/services/TaskService'
import { loadJSON, saveJSON } from '../composables/storage'
import type { ActionResult } from '../groups/useGroups'
import type { Project, Subtask, Task, TaskActivityKind, TaskComment, TaskPriority, TaskStatus } from '../types'
import { todayISO } from '../utils/format'
import { BASE_PROJECTS, createTaskSeed, SEED_NEXT_KEY } from './seed'

// Tài khoản thật dùng API. Chỉ Khách và dữ liệu kiểm thử dùng kho cục bộ.

interface TasksState {
  tasks: Task[]
  projects: Project[]
  nextKey: number
}

const ok = <T>(value: T): ActionResult<T> => ({ ok: true, value })
const fail = (error: string): ActionResult<never> => ({ ok: false, error })

export const tasks = ref<Task[]>([])
/** Mảng reactive (không phải ref) để các nơi cũ vẫn dùng được `projects.find(...)`. */
export const projects = reactive<Project[]>([])
let nextKey = SEED_NEXT_KEY
let loadedFor: string | null = null
export const remoteTasks = ref(false)
const tasksLoading = ref(false)
const taskNotice = ref('')
const creatingTask = ref(false)
const pendingStatus = new Set<string>()
let session = new AbortController()
let loadNumber = 0
let realtimeBound = false

export const meId = computed(() => useAuth().user.value?.id ?? 'guest')
const storageKey = (id: string) => `taskflow:tasks:${id}`
const LEGACY_KEY = 'taskflow:tasks'

const uid = (prefix: string) => `${prefix}-${Math.random().toString(36).slice(2, 9)}${Date.now().toString(36).slice(-3)}`
const now = () => new Date().toISOString()

function load(id: string, demo = false): void {
  if (loadedFor === id) return
  loadedFor = id
  session.abort()
  session = new AbortController()
  pendingStatus.clear()
  creatingTask.value = false
  taskNotice.value = ''
  remoteTasks.value = !demo && id !== 'guest' && !useAuth().isGuest.value
  tasksLoading.value = remoteTasks.value
  if (remoteTasks.value) {
    tasks.value = []
    projects.splice(0)
    return
  }
  const stored = loadJSON<TasksState | null>(storageKey(id), null)
  const valid = stored && Array.isArray(stored.tasks) && Array.isArray(stored.projects)
  const state: TasksState = valid ? stored : { tasks: createTaskSeed(id), projects: BASE_PROJECTS.map((p) => ({ ...p })), nextKey: SEED_NEXT_KEY }
  tasks.value = state.tasks
  projects.splice(0, projects.length, ...state.projects)
  nextKey = state.nextKey
  if (!valid) {
    // Dữ liệu dạng cũ (trước khi có Chờ duyệt / mã TF) không còn dùng
    try {
      localStorage.removeItem(LEGACY_KEY)
    } catch {
      /* bỏ qua */
    }
    commit()
  }
}

function commit(): void {
  if (!remoteTasks.value && loadedFor) saveJSON(storageKey(loadedFor), { tasks: tasks.value, projects: [...projects], nextKey })
}

watch(meId, id => load(id), { immediate: true, flush: 'sync' })

/** Dùng trong unit test: nạp lại dữ liệu mẫu. */
export function __resetTasks(): void {
  try {
    localStorage.removeItem(storageKey(meId.value))
  } catch {
    /* bỏ qua */
  }
  loadedFor = null
  load(meId.value, true)
}

/* ---------------- Tiện ích ---------------- */

const find = (id: string) => tasks.value.find((t) => t.id === id)

function log(task: Task, kind: TaskActivityKind, value: string | null = null): void {
  task.activity.unshift({ id: uid('a'), actorId: meId.value, at: now(), kind, value })
  task.activity.splice(60)
}

function cleanLabels(labels: string[]): string[] {
  const out: string[] = []
  for (const raw of labels) {
    const label = raw.trim().replace(/\s+/g, ' ').slice(0, 24)
    if (label && !out.some((x) => x.toLocaleLowerCase('vi') === label.toLocaleLowerCase('vi'))) out.push(label)
  }
  return out.slice(0, 6)
}

function codeFor(name: string): string {
  const words = name.trim().split(/\s+/).filter(Boolean)
  const letters = words.length > 1 ? words[0][0] + words[words.length - 1][0] : (words[0] ?? '?').slice(0, 2)
  return letters.toLocaleUpperCase('vi')
}

/** Nhóm thật được nạp bất đồng bộ. Không lấy dữ liệu mẫu khi API lỗi. */
export async function syncTaskProjects(
  groups: { id: string; name: string; color: string }[], notice: string,
): Promise<void> {
  if (!remoteTasks.value) return
  const request = ++loadNumber
  const { signal } = session
  taskNotice.value = notice
  tasksLoading.value = !notice

  const list = groups.map(({ id, name, color }) => ({ id, groupId: id, name, color, code: codeFor(name) }))
  projects.splice(0, projects.length, ...list)
  const ids = new Set(list.map(p => p.id))
  tasks.value = tasks.value.filter(t => ids.has(t.projectId))
  // Luôn gỡ việc của nhóm đã rời, kể cả khi đang có thông báo lỗi tải nhóm.
  if (notice) return
  const results = await Promise.allSettled(list.map(p => getProjectTasks(p.id, signal)))
  if (signal.aborted || request !== loadNumber) return

  const current = new Map(tasks.value.map(t => [t.id, t]))
  const failed: string[] = []
  results.forEach((result, i) => {
    if (result.status === 'rejected') {
      if (result.reason instanceof ApiError && result.reason.status === 403) return
      failed.push(list[i].name)
      return
    }
    for (const row of result.value) {
      // Một POST hoặc PATCH có thể vừa hoàn tất trong lúc chờ danh sách.
      if ((current.get(row.id)?.version ?? 0) <= row.version) current.set(row.id, row)
    }
  })
  tasks.value = [...current.values()]
  if (failed.length) taskNotice.value = `Không tải được công việc của ${failed.join(', ')}. Nhấn F5 để thử lại.`
  tasksLoading.value = false
}

export async function refreshProjectTasks(projectId: string): Promise<void> {
  if (!remoteTasks.value || !projects.some((p) => p.id === projectId)) return
  const request = loadNumber
  const { signal } = session
  try {
    const rows = await getProjectTasks(projectId, signal)
    if (signal.aborted || request !== loadNumber || !remoteTasks.value) return
    const pendingMap = new Map(
      tasks.value
        .filter((t) => t.projectId === projectId && pendingStatus.has(t.id))
        .map((t) => [t.id, t]),
    )
    const nextRows = rows.map((row) => {
      const pending = pendingMap.get(row.id)
      return pending && (pending.version ?? 0) >= row.version ? pending : row
    })
    tasks.value = [...tasks.value.filter((t) => t.projectId !== projectId), ...nextRows]
  } catch {
    // Bỏ qua lỗi làm mới nền để tránh làm gián đoạn thao tác hiện tại
  }
}

function maxOrder(status: TaskStatus): number {
  return tasks.value.reduce((m, t) => (t.status === status ? Math.max(m, t.order) : m), -1)
}

const clone = <T>(value: T): T => JSON.parse(JSON.stringify(value)) as T

export const taskCode = (task: Pick<Task, 'key'>) => `TF-${task.key}`

/* =============================================================
 * Tạo / sửa
 * ============================================================= */

export interface CreateTaskInput {
  title: string
  projectId: string
  status?: TaskStatus
  priority?: TaskPriority
  start?: string
  due?: string
  time?: string
  description?: string
  labels?: string[]
  assigneeId?: string | null
  reviewerId?: string | null
}

function taskError(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.status === 401) return 'Phiên đã hết hạn. Hãy đăng nhập lại.'
    if (error.status === 403) return error.message || 'Bạn không có quyền thực hiện thao tác này.'
    if (error.status === 404) return error.message || 'Không tìm thấy nhóm hoặc công việc. Hãy nhấn F5.'
    if (error.status === 400) return error.message || 'Kiểm tra lại tên việc, người nhận và hạn chót.'
    if (error.status === 409) return error.message || 'Công việc đã thay đổi. Hãy tải lại rồi thử lại.'
  }
  return 'Chưa xác nhận được kết quả. Nhấn F5 để kiểm tra trước khi gửi lại.'
}

const START_AFTER_DUE = 'Ngày bắt đầu phải trước hoặc trùng hạn chót.'
/** Ngày bắt đầu tính từ 0 giờ của ngày đó theo giờ máy */
const buildStartDate = (start?: string) => buildDueDate(start, '00:00')

function buildDueDate(due?: string, time?: string): string | null {
  if (!due) return null
  const parsed = new Date(`${due}T${time || '23:59'}`)
  return Number.isNaN(parsed.getTime()) ? null : parsed.toISOString()
}

function acceptTask(row: ServerTask, signal: AbortSignal): ActionResult<Task> {
  if (signal.aborted || !projects.some(p => p.id === row.projectId)) return fail('Phiên hoặc nhóm đã thay đổi.')
  const i = tasks.value.findIndex(t => t.id === row.id)
  if (i < 0) tasks.value.push(row)
  else if ((tasks.value[i].version ?? 0) <= row.version) tasks.value[i] = row
  return ok(row)
}

export async function submitTask(input: CreateTaskInput): Promise<ActionResult<Task>> {
  if (!remoteTasks.value) return createTask(input)
  if (creatingTask.value) return fail('Đang tạo công việc.')
  if (tasksLoading.value) return fail('Đang tải công việc.')
  if (!projects.some(p => p.id === input.projectId)) return fail('Hãy chọn nhóm.')
  const title = input.title.trim()
  if (!title || title.length > 200) return fail('Tên công việc cần từ 1 đến 200 ký tự.')
  if (input.time && !input.due) return fail('Chọn ngày hạn trước khi đặt giờ.')
  const due = input.due ? new Date(`${input.due}T${input.time || '23:59'}`) : null
  if (due && Number.isNaN(due.getTime())) return fail('Hạn chót không hợp lệ.')
  if (input.start && input.due && input.start > input.due) return fail(START_AFTER_DUE)

  const { signal } = session
  creatingTask.value = true
  try {
    const row = await postProjectTask(input.projectId, {
      title,
      description: input.description?.trim() ?? '',
      status: input.status ?? 'todo',
      priority: input.priority ?? 'medium',
      assigneeId: input.assigneeId ?? null,
      reviewerId: input.reviewerId ?? null,
      labels: cleanLabels(input.labels ?? []),
      ...(input.start && { startDate: buildStartDate(input.start) }),
      dueDate: due?.toISOString() ?? null,
      dueTime: input.time || null,
    }, signal)
    return acceptTask(row, signal)
  } catch (error) {
    return fail(taskError(error))
  } finally {
    if (!signal.aborted) creatingTask.value = false
  }
}

function reorderLocalColumn(
  projectId: string,
  status: TaskStatus,
  target: Task,
  beforeId?: string | null,
): void {
  const siblings = tasks.value
    .filter(x => x.projectId === projectId && x.status === status && x.id !== target.id)
    .sort((a, b) => a.order - b.order || a.key - b.key)

  let index = siblings.length
  if (beforeId) {
    const found = siblings.findIndex(x => x.id === beforeId)
    if (found >= 0) index = found
  }

  siblings.splice(index, 0, target)
  for (let i = 0; i < siblings.length; i++) siblings[i].order = i
}

export async function saveTaskStatus(task: Task, status: TaskStatus): Promise<ActionResult<Task>> {
  const { projectId, id, version } = task
  if (!remoteTasks.value || version == null) return fail('Thiếu phiên bản công việc. Nhấn F5.')
  if (pendingStatus.has(id)) return fail('Đang lưu trạng thái.')
  const { signal } = session
  pendingStatus.add(id)
  try {
    const row = await patchTaskStatus(projectId, id, status, version, signal)
    const r = acceptTask(row, signal)
    if (r.ok) reorderLocalColumn(row.projectId, row.status, row, null)
    return r
  } catch (error) {
    if (!signal.aborted && error instanceof ApiError && error.status === 409) {
      return handleStaleTask(projectId, id, signal)
    }
    return fail(taskError(error))
  } finally {
    if (!signal.aborted) pendingStatus.delete(id)
  }
}

async function handleStaleTask(projectId: string, id: string, signal: AbortSignal): Promise<ActionResult<never>> {
  try {
    const rows = await getProjectTasks(projectId, signal)
    let found = false
    for (const row of rows) {
      if (acceptTask(row, signal).ok && row.id === id) found = true
    }
    if (found) {
      return fail('Việc đã thay đổi. Đã tải bản mới, hãy kiểm tra trước khi đổi lại.')
    }
  } catch {
    /* bỏ qua */
  }
  return fail('Việc đã thay đổi. Nhấn F5 để xem bản mới.')
}

export async function updateTaskRemote(
  id: string,
  patch: TaskPatch & { status?: TaskStatus; beforeId?: string | null; moveToEnd?: boolean },
): Promise<ActionResult<Task>> {
  if (!remoteTasks.value) return updateTask(id, patch)
  const t = find(id)
  if (!t || t.version == null) return fail('Không tìm thấy công việc hoặc thiếu phiên bản.')
  if (pendingStatus.has(id)) return fail('Đang lưu thay đổi cho công việc này.')

  const sourceProjectId = t.projectId
  const body: UpdateProjectTask = { version: t.version }
  if (patch.title !== undefined) {
    const clean = patch.title.trim()
    if (!clean) return fail('Tên công việc không được để trống.')
    if (clean.length > 200) return fail('Tên công việc tối đa 200 ký tự.')
    body.title = clean
  }
  if (patch.description !== undefined) body.description = patch.description.trim().slice(0, 4000)
  if (patch.priority !== undefined) body.priority = patch.priority
  if (patch.status !== undefined) body.status = patch.status
  if (patch.labels !== undefined) body.labels = cleanLabels(patch.labels)
  if (patch.due !== undefined) {
    if (patch.due && !/^\d{4}-\d{2}-\d{2}$/.test(patch.due)) return fail('Ngày không hợp lệ.')
    body.hasDueDate = true
    body.dueDate = buildDueDate(patch.due, patch.time ?? t.time)
  }
  if (patch.start !== undefined) {
    const due = patch.due ?? t.due
    if (patch.start && due && patch.start > due) return fail(START_AFTER_DUE)
    body.hasStartDate = true
    body.startDate = buildStartDate(patch.start)
  }
  if (patch.time !== undefined) {
    body.hasDueTime = true
    body.dueTime = patch.time || null
  }
  if (patch.assigneeId !== undefined) {
    body.hasAssigneeId = true
    body.assigneeId = patch.assigneeId
  }
  if (patch.reviewerId !== undefined) {
    body.hasReviewerId = true
    body.reviewerId = patch.reviewerId
  }
  if (patch.projectId !== undefined && patch.projectId !== t.projectId) {
    body.targetProjectId = Number(patch.projectId)
  }
  if (patch.beforeId !== undefined) {
    if (patch.beforeId && /^\d+$/.test(patch.beforeId)) body.beforeTaskId = Number(patch.beforeId)
    else body.moveToEnd = true
  } else if (patch.moveToEnd) {
    body.moveToEnd = true
  }

  const nextProjectId = patch.projectId ?? t.projectId
  const nextStatus = patch.status ?? t.status
  const reordering =
    patch.beforeId !== undefined || !!patch.moveToEnd || nextStatus !== t.status || nextProjectId !== t.projectId
  const desiredBeforeId = patch.beforeId !== undefined ? patch.beforeId : null

  const prevStatus = t.status
  const prevProjectId = t.projectId
  const prevPriority = t.priority
  const prevAssigneeId = t.assigneeId
  const prevOrders = new Map<string, number>()
  let expectedOrder: number | null = null

  if (reordering) {
    for (const item of tasks.value) {
      if (item.projectId === prevProjectId || item.projectId === nextProjectId) {
        prevOrders.set(item.id, item.order)
      }
    }
    t.projectId = nextProjectId
    t.status = nextStatus
    if (patch.priority !== undefined) t.priority = patch.priority
    if (patch.assigneeId !== undefined) t.assigneeId = patch.assigneeId
    reorderLocalColumn(nextProjectId, nextStatus, t, desiredBeforeId)
    expectedOrder = t.order
  }

  const { signal } = session
  pendingStatus.add(id)
  try {
    const updated = await putProjectTask(sourceProjectId, id, body, signal)
    const accepted = acceptTask(updated, signal)
    if (body.targetProjectId || (expectedOrder !== null && updated.order !== expectedOrder)) {
      const refreshed = await getProjectTasks(updated.projectId, signal)
      if (!signal.aborted) {
        for (const r of refreshed) acceptTask(r, signal)
      }
    } else if (reordering && accepted.ok) {
      reorderLocalColumn(updated.projectId, updated.status, updated, desiredBeforeId)
    }
    return accepted
  } catch (error) {
    if (reordering && !signal.aborted) {
      t.projectId = prevProjectId
      t.status = prevStatus
      t.priority = prevPriority
      t.assigneeId = prevAssigneeId
      for (const [taskId, ord] of prevOrders) {
        const item = find(taskId)
        if (item) item.order = ord
      }
    }
    if (!signal.aborted && error instanceof ApiError && error.status === 409) {
      return handleStaleTask(sourceProjectId, id, signal)
    }
    return fail(taskError(error))
  } finally {
    if (!signal.aborted) pendingStatus.delete(id)
  }
}

export async function moveTaskRemote(id: string, to: MoveTarget): Promise<ActionResult<Task>> {
  if (!remoteTasks.value) return moveTask(id, to)
  return updateTaskRemote(id, to)
}

export async function approveTaskRemote(id: string): Promise<ActionResult<Task>> {
  if (!remoteTasks.value) return approveTask(id)
  const t = find(id)
  if (!t || t.version == null) return fail('Không tìm thấy công việc.')
  if (t.status !== 'review') return fail('Chỉ duyệt được việc đang chờ duyệt.')
  const { signal } = session
  pendingStatus.add(id)
  try {
    const updated = await postApproveTask(t.projectId, id, t.version, signal)
    const r = acceptTask(updated, signal)
    if (r.ok) reorderLocalColumn(updated.projectId, updated.status, updated, null)
    return r
  } catch (error) {
    if (!signal.aborted && error instanceof ApiError && error.status === 409) {
      return handleStaleTask(t.projectId, id, signal)
    }
    return fail(taskError(error))
  } finally {
    if (!signal.aborted) pendingStatus.delete(id)
  }
}

export async function requestChangesRemote(id: string): Promise<ActionResult<Task>> {
  if (!remoteTasks.value) return requestChanges(id)
  const t = find(id)
  if (!t || t.version == null) return fail('Không tìm thấy công việc.')
  if (t.status !== 'review') return fail('Chỉ yêu cầu sửa với việc đang chờ duyệt.')
  const { signal } = session
  pendingStatus.add(id)
  try {
    const updated = await postRequestChangesTask(t.projectId, id, t.version, signal)
    const r = acceptTask(updated, signal)
    if (r.ok) reorderLocalColumn(updated.projectId, updated.status, updated, null)
    return r
  } catch (error) {
    if (!signal.aborted && error instanceof ApiError && error.status === 409) {
      return handleStaleTask(t.projectId, id, signal)
    }
    return fail(taskError(error))
  } finally {
    if (!signal.aborted) pendingStatus.delete(id)
  }
}

export async function duplicateTaskRemote(id: string): Promise<ActionResult<Task>> {
  if (!remoteTasks.value) return duplicateTask(id)
  const t = find(id)
  if (!t) return fail('Không tìm thấy công việc.')
  const { signal } = session
  try {
    const created = await postDuplicateTask(t.projectId, id, signal)
    return acceptTask(created, signal)
  } catch (error) {
    return fail(taskError(error))
  }
}

export async function deleteTasksRemote(ids: string[]): Promise<ActionResult<number>> {
  if (!remoteTasks.value) return ok(deleteTasks(ids))
  const byProject = new Map<string, string[]>()
  for (const id of ids) {
    const t = find(id)
    if (!t) continue
    byProject.set(t.projectId, [...(byProject.get(t.projectId) ?? []), id])
  }
  if (!byProject.size) return fail('Không tìm thấy công việc để xoá.')

  const { signal } = session
  let count = 0
  try {
    for (const [projectId, groupIds] of byProject.entries()) {
      if (groupIds.length === 1) {
        await deleteProjectTask(projectId, groupIds[0], signal)
        if (signal.aborted) return fail('Phiên đã thay đổi.')
        tasks.value = tasks.value.filter(t => t.id !== groupIds[0])
        count++
      } else {
        const res = await postBulkTasks(projectId, { action: 'delete', taskIds: groupIds.map(Number) }, signal)
        if (signal.aborted) return fail('Phiên đã thay đổi.')
        const deletedSet = new Set(res.deletedIds.map(String))
        tasks.value = tasks.value.filter(t => !deletedSet.has(t.id))
        count += deletedSet.size
      }
    }
    return ok(count)
  } catch (error) {
    return fail(taskError(error))
  }
}

export async function bulkUpdateTasksRemote(
  ids: string[],
  action: Omit<BulkTaskActionBody, 'taskIds'>,
): Promise<ActionResult<Task[]>> {
  const byProject = new Map<string, number[]>()
  for (const id of ids) {
    const t = find(id)
    if (!t) continue
    byProject.set(t.projectId, [...(byProject.get(t.projectId) ?? []), Number(id)])
  }
  if (!byProject.size) return fail('Không tìm thấy công việc đã chọn.')

  const { signal } = session
  const updatedAll: Task[] = []
  try {
    for (const [projectId, taskIds] of byProject.entries()) {
      const res = await postBulkTasks(projectId, { ...action, taskIds }, signal)
      if (signal.aborted) return fail('Phiên đã thay đổi.')
      for (const row of res.tasks) {
        const r = acceptTask(row, signal)
        if (r.ok) updatedAll.push(r.value)
      }
    }
    return ok(updatedAll)
  } catch (error) {
    return fail(taskError(error))
  }
}

export async function restoreRemote(saved: Task[]): Promise<ActionResult<null>> {
  if (!remoteTasks.value) {
    restore(saved)
    return ok(null)
  }
  const { signal } = session
  try {
    for (const copy of saved) {
      const current = find(copy.id)
      if (current && current.version != null) {
        const siblings = tasks.value
          .filter(x => x.projectId === copy.projectId && x.status === copy.status && x.id !== copy.id)
          .sort((a, b) => a.order - b.order || a.key - b.key)
        const before = siblings[copy.order]
        const beforeId = before?.id ?? null
        const row = await putProjectTask(current.projectId, current.id, {
          version: current.version,
          title: copy.title,
          description: copy.description,
          status: copy.status,
          priority: copy.priority,
          ...(copy.start !== current.start && { hasStartDate: true, startDate: buildStartDate(copy.start) }),
          hasDueDate: true,
          dueDate: buildDueDate(copy.due, copy.time),
          hasDueTime: true,
          dueTime: copy.time || null,
          labels: copy.labels,
          hasAssigneeId: true,
          assigneeId: copy.assigneeId,
          hasReviewerId: true,
          reviewerId: copy.reviewerId,
          targetProjectId: Number(copy.projectId),
          beforeTaskId: beforeId && /^\d+$/.test(beforeId) ? Number(beforeId) : null,
          moveToEnd: !beforeId,
        }, signal)
        if (acceptTask(row, signal).ok) {
          reorderLocalColumn(row.projectId, row.status, row, beforeId)
        }
      } else {
        const recreated = await postProjectTask(copy.projectId, {
          title: copy.title,
          description: copy.description,
          status: copy.status,
          priority: copy.priority,
          assigneeId: copy.assigneeId,
          reviewerId: copy.reviewerId,
          labels: copy.labels,
          ...(copy.start && (!copy.due || copy.start <= copy.due) && { startDate: buildStartDate(copy.start) }),
          dueDate: buildDueDate(copy.due, copy.time),
          dueTime: copy.time || null,
          subtasks: copy.subtasks.map(s => ({ title: s.title, done: s.done, assigneeId: s.assigneeId ?? null })),
        }, signal)
        acceptTask(recreated, signal)
      }
    }
    return ok(null)
  } catch (error) {
    return fail(taskError(error))
  }
}

export async function addSubtaskRemote(id: string, title: string): Promise<ActionResult<Task>> {
  if (!remoteTasks.value) {
    const r = addSubtask(id, title)
    return r.ok ? ok(find(id)!) : r
  }
  const t = find(id)
  if (!t) return fail('Không tìm thấy công việc.')
  const clean = title.trim()
  if (!clean) return fail('Nhập tên việc con.')
  const { signal } = session
  try {
    const updated = await postTaskSubtask(t.projectId, id, clean.slice(0, 200), signal)
    return acceptTask(updated, signal)
  } catch (error) {
    return fail(taskError(error))
  }
}

export async function toggleSubtaskRemote(id: string, subId: string): Promise<ActionResult<Task>> {
  if (!remoteTasks.value) {
    toggleSubtask(id, subId)
    return ok(find(id)!)
  }
  const t = find(id)
  const s = t?.subtasks.find(x => x.id === subId)
  if (!t || !s) return fail('Không tìm thấy việc con.')
  const { signal } = session
  try {
    const updated = await patchTaskSubtask(t.projectId, id, subId, { done: !s.done }, signal)
    return acceptTask(updated, signal)
  } catch (error) {
    return fail(taskError(error))
  }
}

export async function renameSubtaskRemote(id: string, subId: string, title: string): Promise<ActionResult<Task>> {
  if (!remoteTasks.value) {
    const r = renameSubtask(id, subId, title)
    return r.ok ? ok(find(id)!) : r
  }
  const t = find(id)
  if (!t) return fail('Không tìm thấy công việc.')
  const clean = title.trim()
  if (!clean) return fail('Tên việc con không được để trống.')
  const { signal } = session
  try {
    const updated = await patchTaskSubtask(t.projectId, id, subId, { title: clean.slice(0, 200) }, signal)
    return acceptTask(updated, signal)
  } catch (error) {
    return fail(taskError(error))
  }
}

export async function removeSubtaskRemote(id: string, subId: string): Promise<ActionResult<Task>> {
  if (!remoteTasks.value) {
    removeSubtask(id, subId)
    return ok(find(id)!)
  }
  const t = find(id)
  if (!t) return fail('Không tìm thấy công việc.')
  const { signal } = session
  try {
    const updated = await deleteTaskSubtask(t.projectId, id, subId, signal)
    return acceptTask(updated, signal)
  } catch (error) {
    return fail(taskError(error))
  }
}

export async function addCommentRemote(id: string, text: string): Promise<ActionResult<Task>> {
  if (!remoteTasks.value) {
    const r = addComment(id, text)
    return r.ok ? ok(find(id)!) : r
  }
  const t = find(id)
  if (!t) return fail('Không tìm thấy công việc.')
  const body = text.trim()
  if (!body) return fail('Nhập nội dung bình luận.')
  if (body.length > 2000) return fail('Bình luận tối đa 2000 ký tự.')
  const { signal } = session
  try {
    const updated = await postTaskComment(t.projectId, id, body, signal)
    return acceptTask(updated, signal)
  } catch (error) {
    return fail(taskError(error))
  }
}

export async function shareTaskRemote(id: string, note?: string): Promise<ActionResult<ShareTaskResult>> {
  const t = find(id)
  if (!t) return fail('Không tìm thấy công việc.')
  const { signal } = session
  try {
    const res = await postShareTask(t.projectId, id, note ? { note } : undefined, signal)
    return ok(res)
  } catch (error) {
    return fail(taskError(error))
  }
}

export function createTask(input: CreateTaskInput): ActionResult<Task> {
  if (remoteTasks.value) return fail('Dùng biểu mẫu tạo việc của nhóm.')
  const title = input.title.trim()
  if (!title) return fail('Nhập tên công việc.')
  if (title.length > 200) return fail('Tên công việc tối đa 200 ký tự.')
  if (!projects.some((p) => p.id === input.projectId)) return fail('Không tìm thấy nhóm/dự án.')
  if (input.start && input.due && input.start > input.due) return fail(START_AFTER_DUE)
  const status = input.status ?? 'todo'
  const task: Task = {
    id: uid('t'),
    key: nextKey++,
    title,
    description: input.description?.trim() ?? '',
    projectId: input.projectId,
    status,
    priority: input.priority ?? 'medium',
    start: input.start || undefined,
    due: input.due || todayISO(),
    time: input.time || undefined,
    labels: cleanLabels(input.labels ?? []),
    assigneeId: input.assigneeId ?? null,
    reviewerId: input.reviewerId ?? null,
    subtasks: [],
    comments: [],
    activity: [],
    createdAt: now(),
    completedAt: status === 'done' ? now() : null,
    order: maxOrder(status) + 1,
  }
  log(task, 'created')
  tasks.value.push(task)
  commit()
  return ok(task)
}

export type TaskPatch = Partial<
  Pick<Task, 'title' | 'description' | 'priority' | 'start' | 'due' | 'time' | 'labels' | 'assigneeId' | 'reviewerId' | 'projectId'>
>

export function updateTask(id: string, patch: TaskPatch): ActionResult<Task> {
  if (remoteTasks.value) return fail('Thao tác này chưa hỗ trợ trên máy chủ.')
  const t = find(id)
  if (!t) return fail('Không tìm thấy công việc.')
  if (patch.title !== undefined) {
    const title = patch.title.trim()
    if (!title) return fail('Tên công việc không được để trống.')
    if (title.length > 200) return fail('Tên công việc tối đa 200 ký tự.')
    if (title !== t.title) {
      t.title = title
      log(t, 'title', title)
    }
  }
  if (patch.description !== undefined) t.description = patch.description.trim().slice(0, 4000)
  if (patch.priority !== undefined && patch.priority !== t.priority) {
    t.priority = patch.priority
    log(t, 'priority', patch.priority)
  }
  if (patch.due !== undefined && patch.due && patch.due !== t.due) {
    if (!/^\d{4}-\d{2}-\d{2}$/.test(patch.due)) return fail('Ngày không hợp lệ.')
    t.due = patch.due
    log(t, 'due', patch.due)
  }
  if (patch.start !== undefined) {
    if (patch.start && t.due && patch.start > t.due) return fail(START_AFTER_DUE)
    t.start = patch.start || undefined
  }
  if (patch.time !== undefined) t.time = patch.time || undefined
  if (patch.labels !== undefined) t.labels = cleanLabels(patch.labels)
  if (patch.assigneeId !== undefined && patch.assigneeId !== t.assigneeId) {
    t.assigneeId = patch.assigneeId
    log(t, 'assignee', patch.assigneeId)
  }
  if (patch.reviewerId !== undefined && patch.reviewerId !== t.reviewerId) {
    t.reviewerId = patch.reviewerId
    log(t, 'reviewer', patch.reviewerId)
  }
  if (patch.projectId !== undefined && patch.projectId !== t.projectId) {
    if (!projects.some((p) => p.id === patch.projectId)) return fail('Không tìm thấy nhóm/dự án.')
    t.projectId = patch.projectId
    log(t, 'project', patch.projectId)
  }
  commit()
  return ok(t)
}

export interface MoveTarget {
  status?: TaskStatus
  projectId?: string
  assigneeId?: string | null
  priority?: TaskPriority
  /** Chèn trước thẻ này; `null` = cuối cột; bỏ trống = giữ vị trí nếu không đổi trạng thái */
  beforeId?: string | null
}

/** Đổi trạng thái (và làn) của thẻ — dùng cho kéo thả, menu trạng thái và thao tác hàng loạt. */
export function moveTask(id: string, to: MoveTarget): ActionResult<Task> {
  if (remoteTasks.value) return fail('Thao tác này chưa hỗ trợ trên máy chủ.')
  const t = find(id)
  if (!t) return fail('Không tìm thấy công việc.')
  if (to.projectId !== undefined && to.projectId !== t.projectId) {
    const r = updateTask(id, { projectId: to.projectId })
    if (!r.ok) return r
  }
  if (to.assigneeId !== undefined && to.assigneeId !== t.assigneeId) updateTask(id, { assigneeId: to.assigneeId })
  if (to.priority !== undefined && to.priority !== t.priority) updateTask(id, { priority: to.priority })

  const target = to.status ?? t.status
  const changed = target !== t.status
  if (changed) {
    t.status = target
    t.completedAt = target === 'done' ? now() : null
    log(t, 'status', target)
  }
  if (changed || to.beforeId !== undefined) {
    const column = tasks.value.filter((x) => x.status === target && x.id !== t.id).sort((a, b) => a.order - b.order)
    let index = column.length
    if (to.beforeId) {
      const i = column.findIndex((x) => x.id === to.beforeId)
      if (i >= 0) index = i
    }
    column.splice(index, 0, t)
    column.forEach((x, i) => (x.order = i))
  }
  commit()
  return ok(t)
}

export function setStatus(id: string, status: TaskStatus): ActionResult<Task> {
  return moveTask(id, { status })
}

/** Người duyệt chấp nhận: Chờ duyệt → Hoàn tất. */
export function approveTask(id: string): ActionResult<Task> {
  if (remoteTasks.value) return fail('Thao tác này chưa hỗ trợ trên máy chủ.')
  const t = find(id)
  if (!t) return fail('Không tìm thấy công việc.')
  if (t.status !== 'review') return fail('Chỉ duyệt được việc đang chờ duyệt.')
  moveTask(id, { status: 'done' })
  if (t.activity[0]?.kind === 'status') t.activity.shift()
  log(t, 'approved')
  commit()
  return ok(t)
}

/** Người duyệt trả lại: Chờ duyệt → Đang làm. */
export function requestChanges(id: string): ActionResult<Task> {
  if (remoteTasks.value) return fail('Thao tác này chưa hỗ trợ trên máy chủ.')
  const t = find(id)
  if (!t) return fail('Không tìm thấy công việc.')
  if (t.status !== 'review') return fail('Chỉ yêu cầu sửa với việc đang chờ duyệt.')
  moveTask(id, { status: 'doing' })
  if (t.activity[0]?.kind === 'status') t.activity.shift()
  log(t, 'changes')
  commit()
  return ok(t)
}

/** Dùng ở Tổng quan: bấm ô tích để xong / làm lại. */
export function toggleDone(id: string): void {
  const t = find(id)
  if (!t) return
  const next = t.status === 'done' ? 'todo' : 'done'
  if (remoteTasks.value) {
    void saveTaskStatus(t, next)
    return
  }
  moveTask(id, { status: next })
}

export function deleteTasks(ids: string[]): number {
  if (remoteTasks.value) return 0
  const set = new Set(ids)
  const before = tasks.value.length
  tasks.value = tasks.value.filter((t) => !set.has(t.id))
  commit()
  return before - tasks.value.length
}

export function duplicateTask(id: string): ActionResult<Task> {
  if (remoteTasks.value) return fail('Thao tác này chưa hỗ trợ trên máy chủ.')
  const t = find(id)
  if (!t) return fail('Không tìm thấy công việc.')
  const r = createTask({
    title: `${t.title} (bản sao)`.slice(0, 200),
    projectId: t.projectId,
    priority: t.priority,
    start: t.start,
    due: t.due,
    time: t.time,
    description: t.description,
    labels: t.labels,
    assigneeId: t.assigneeId,
    reviewerId: t.reviewerId,
  })
  if (r.ok) {
    r.value.subtasks = t.subtasks.map((s) => ({ ...s, id: uid('s'), done: false }))
    commit()
  }
  return r
}

/* ---------------- Hoàn tác ---------------- */

/** Chụp lại trạng thái các việc trước khi thay đổi, để nút "Hoàn tác" trả về. */
export function snapshot(ids: string[]): Task[] {
  return ids.map(find).filter((t): t is Task => !!t).map(clone)
}

export function restore(saved: Task[]): void {
  if (remoteTasks.value) return
  for (const copy of saved) {
    const i = tasks.value.findIndex((t) => t.id === copy.id)
    if (i >= 0) tasks.value.splice(i, 1, clone(copy))
    else tasks.value.push(clone(copy))
  }
  commit()
}

/* ---------------- Việc con ---------------- */

export function addSubtask(id: string, title: string): ActionResult<Subtask> {
  if (remoteTasks.value) return fail('Thao tác này chưa hỗ trợ trên máy chủ.')
  const t = find(id)
  if (!t) return fail('Không tìm thấy công việc.')
  const name = title.trim()
  if (!name) return fail('Nhập tên việc con.')
  if (t.subtasks.length >= 30) return fail('Tối đa 30 việc con.')
  const sub: Subtask = { id: uid('s'), title: name.slice(0, 200), done: false, assigneeId: null }
  t.subtasks.push(sub)
  log(t, 'subtask-add', sub.title)
  commit()
  return ok(sub)
}

export function toggleSubtask(id: string, subId: string): void {
  if (remoteTasks.value) return
  const t = find(id)
  const s = t?.subtasks.find((x) => x.id === subId)
  if (!t || !s) return
  s.done = !s.done
  if (s.done) log(t, 'subtask-done', s.title)
  commit()
}

export function renameSubtask(id: string, subId: string, title: string): ActionResult<Subtask> {
  if (remoteTasks.value) return fail('Thao tác này chưa hỗ trợ trên máy chủ.')
  const s = find(id)?.subtasks.find((x) => x.id === subId)
  if (!s) return fail('Không tìm thấy việc con.')
  const name = title.trim()
  if (!name) return fail('Tên việc con không được để trống.')
  s.title = name.slice(0, 200)
  commit()
  return ok(s)
}

export function removeSubtask(id: string, subId: string): void {
  if (remoteTasks.value) return
  const t = find(id)
  if (!t) return
  t.subtasks = t.subtasks.filter((x) => x.id !== subId)
  commit()
}

/* ---------------- Bình luận ---------------- */

export function addComment(id: string, text: string): ActionResult<TaskComment> {
  if (remoteTasks.value) return fail('Thao tác này chưa hỗ trợ trên máy chủ.')
  const t = find(id)
  if (!t) return fail('Không tìm thấy công việc.')
  const body = text.trim()
  if (!body) return fail('Nhập nội dung bình luận.')
  if (body.length > 2000) return fail('Bình luận tối đa 2000 ký tự.')
  const comment: TaskComment = { id: uid('c'), authorId: meId.value, at: now(), text: body }
  t.comments.push(comment)
  commit()
  return ok(comment)
}

/* ---------------- Dự án ↔ Nhóm ---------------- */

/** Mỗi nhóm bên mục Nhóm có một dự án tương ứng để gom công việc. */
export function ensureProject(group: { id: string; name: string; color: string }): Project {
  const existing = projects.find((p) => p.groupId === group.id)
  if (existing) return existing
  const project: Project = { id: `p-${group.id}`, name: group.name, color: group.color, code: codeFor(group.name), groupId: group.id }
  projects.push(project)
  commit()
  return project
}

export function syncProject(groupId: string, patch: { name?: string; color?: string }): void {
  const p = projects.find((x) => x.groupId === groupId)
  if (!p) return
  if (patch.name) {
    p.name = patch.name
    // Mã của dự án mẫu giữ nguyên như thiết kế
    if (!BASE_PROJECTS.some((b) => b.id === p.id)) p.code = codeFor(patch.name)
  }
  if (patch.color) p.color = patch.color
  commit()
}

/** Nhóm bị xoá/rời: bỏ dự án nếu chưa có việc nào, còn việc thì giữ lại. */
export function releaseProject(groupId: string): void {
  const i = projects.findIndex((p) => p.groupId === groupId)
  if (i < 0) return
  if (!tasks.value.some((t) => t.projectId === projects[i].id)) projects.splice(i, 1)
  commit()
}

/* =============================================================
 * API dùng trong component
 * ============================================================= */

export function useTasks() {
  load(meId.value)
  if (!realtimeBound) {
    realtimeBound = true
    chatRealtime.on((ev) => {
      if (ev.type === 'TasksUpdated' && remoteTasks.value) {
        void refreshProjectTasks(String(ev.projectId))
      }
    })
  }

  const projectOf = (id: string) => projects.find((p) => p.id === id)
  const taskById = (id: string) => find(id)

  /** Nhận "TF-128", "tf128" hoặc "128". */
  function taskByCode(code: string): Task | undefined {
    const n = Number(code.replace(/^tf-?/i, ''))
    return Number.isFinite(n) ? tasks.value.find((t) => t.key === n) : undefined
  }

  const labelsInUse = computed(() =>
    [...new Set(tasks.value.flatMap((t) => t.labels))].sort((a, b) => a.localeCompare(b, 'vi')),
  )

  /** Việc cần mình xử lý: được giao mà chưa xong, hoặc đang chờ mình duyệt. */
  const myOpenCount = computed(
    () =>
      tasks.value.filter(
        (t) => (t.assigneeId === meId.value && t.status !== 'done') || (t.reviewerId === meId.value && t.status === 'review'),
      ).length,
  )

  return {
    tasks,
    projects,
    remoteTasks,
    tasksLoading,
    taskNotice,
    creatingTask,
    submitTask,
    meId,
    projectOf,
    taskById,
    taskByCode,
    labelsInUse,
    myOpenCount,
    taskCode,
    createTask,
    updateTask,
    updateTaskRemote,
    moveTask,
    moveTaskRemote,
    setStatus,
    approveTask,
    approveTaskRemote,
    requestChanges,
    requestChangesRemote,
    toggleDone,
    deleteTasks,
    deleteTasksRemote,
    bulkUpdateTasksRemote,
    duplicateTask,
    duplicateTaskRemote,
    snapshot,
    restore,
    restoreRemote,
    addSubtask,
    addSubtaskRemote,
    toggleSubtask,
    toggleSubtaskRemote,
    renameSubtask,
    renameSubtaskRemote,
    removeSubtask,
    removeSubtaskRemote,
    addComment,
    addCommentRemote,
    shareTaskRemote,
    ensureProject,
  }
}
