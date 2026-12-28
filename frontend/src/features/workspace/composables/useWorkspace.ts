import { computed, ref, watch } from 'vue'
import { useAuth } from '@/features/auth/composables/useAuth'
import { chatRealtime } from '@/services/ChatRealtimeService'
import {
  deleteNotification,
  getNotifications,
  markAllNotificationsRead as apiMarkAllNotificationsRead,
  markNotificationRead as apiMarkNotificationRead,
  type NotificationDto,
} from '@/services/NotificationService'
import { createMockNotifications } from '../data/mock'
import { createTask, meId, projects, tasks, toggleDone, useTasks } from '../tasks/taskStore'
import type { AppNotification, Task, TaskPriority, TaskStatus } from '../types'
import { todayISO } from '../utils/format'
import { announce } from './deviceNotify'

const MAX_NOTIFICATIONS = 100
const REFRESH_THROTTLE_MS = 30_000
const POLL_INTERVAL_MS = 5 * 60_000

const notifications = ref<AppNotification[]>(createMockNotifications())
const notificationsLoading = ref(false)
const notificationsError = ref('')

let remoteNotifications = false
let bound = false
let lastFetchedAt = 0
let fetchAbort: AbortController | null = null
let pollTimer: ReturnType<typeof setInterval> | null = null
let sessionVersion = 0

function toAppNotification(dto: NotificationDto): AppNotification {
  return {
    id: String(dto.id),
    kind: dto.kind,
    title: dto.title,
    body: dto.body,
    at: dto.createdAt,
    read: dto.read,
    projectId: dto.projectId != null ? String(dto.projectId) : null,
    projectName: dto.projectName ?? null,
    channelId: dto.channelId != null ? String(dto.channelId) : null,
    messageId: dto.messageId != null ? String(dto.messageId) : null,
    taskId: dto.taskId != null ? String(dto.taskId) : null,
    eventId: dto.eventId != null ? String(dto.eventId) : null,
    eventDate: dto.eventDate ?? null,
  }
}

function stopPolling(): void {
  if (pollTimer) {
    clearInterval(pollTimer)
    pollTimer = null
  }
}

export async function refreshNotifications(force = false): Promise<void> {
  if (!remoteNotifications) return
  const now = Date.now()
  if (!force && now - lastFetchedAt < REFRESH_THROTTLE_MS) return

  fetchAbort?.abort()
  const ctrl = new AbortController()
  fetchAbort = ctrl
  const version = sessionVersion

  notificationsLoading.value = true
  try {
    const res = await getNotifications({ limit: 40 }, ctrl.signal)
    if (ctrl.signal.aborted || version !== sessionVersion || !remoteNotifications) return
    notifications.value = res.items.map(toAppNotification).slice(0, MAX_NOTIFICATIONS)
    notificationsError.value = ''
    lastFetchedAt = Date.now()
    // Nhắc hạn được máy chủ tạo lúc tải danh sách, không đẩy qua realtime
    announce(notifications.value)
  } catch (err) {
    if (ctrl.signal.aborted || version !== sessionVersion) return
    notificationsError.value = err instanceof Error ? err.message : 'Không tải được thông báo.'
  } finally {
    if (version === sessionVersion) {
      notificationsLoading.value = false
    }
  }
}

function setupSession(id: string | null, guest: boolean): void {
  sessionVersion++
  fetchAbort?.abort()
  fetchAbort = null
  stopPolling()
  notificationsLoading.value = false
  notificationsError.value = ''
  lastFetchedAt = 0

  remoteNotifications = !!id && id !== 'guest' && !guest
  if (!remoteNotifications) {
    notifications.value = createMockNotifications()
    return
  }

  notifications.value = []
  void refreshNotifications(true)

  if (typeof window !== 'undefined') {
    pollTimer = setInterval(() => {
      void refreshNotifications(false)
    }, POLL_INTERVAL_MS)
  }
}

function ensureBound(): void {
  if (bound) return
  bound = true
  const { user, isGuest } = useAuth()

  watch(
    () => [user.value?.id ?? null, isGuest.value] as const,
    ([id, guest]) => setupSession(id, guest),
    { immediate: true, flush: 'sync' },
  )

  chatRealtime.on((ev) => {
    if (!remoteNotifications) return
    if (ev.type === 'NotificationCreated') {
      const next = toAppNotification(ev.notification)
      notifications.value = [
        next,
        ...notifications.value.filter((n) => n.id !== next.id),
      ].slice(0, MAX_NOTIFICATIONS)
      announce([next])
    } else if (ev.type === 'NotificationsRead') {
      if (ev.all) {
        notifications.value = notifications.value.map((n) => ({ ...n, read: true }))
      } else if (ev.notificationId != null) {
        const targetId = String(ev.notificationId)
        notifications.value = notifications.value.map((n) =>
          n.id === targetId ? { ...n, read: true } : n,
        )
      }
    } else if (ev.type === 'Reconnected') {
      void refreshNotifications(true)
    }
  })
}

/** Dùng trong unit test: khởi tạo lại trạng thái thông báo theo phiên hiện tại. */
export function __resetNotifications(): void {
  const { user, isGuest } = useAuth()
  setupSession(user.value?.id ?? null, isGuest.value)
}

export interface NewTaskInput {
  title: string
  projectId: string
  priority: TaskPriority
  due: string
  time?: string
}

export function useWorkspace() {
  useTasks()
  ensureBound()

  const statusCounts = computed(() => {
    const counts: Record<TaskStatus, number> = { todo: 0, doing: 0, review: 0, done: 0 }
    for (const task of tasks.value) counts[task.status]++
    return counts
  })

  const totalTasks = computed(() => tasks.value.length)
  const openTaskCount = computed(() => totalTasks.value - statusCounts.value.done)
  const completionRate = computed(() =>
    totalTasks.value ? statusCounts.value.done / totalTasks.value : 0,
  )

  const projectStats = computed(() =>
    projects.map((project) => {
      const own = tasks.value.filter((task) => task.projectId === project.id)
      const done = own.filter((task) => task.status === 'done').length
      return {
        ...project,
        total: own.length,
        open: own.length - done,
        progress: own.length ? done / own.length : 0,
      }
    }),
  )

  /** Việc hạn hôm nay, việc chưa xong lên trước rồi xếp theo giờ. */
  const todayTasks = computed(() =>
    tasks.value
      .filter((task) => task.due === todayISO())
      .sort(
        (a, b) =>
          Number(a.status === 'done') - Number(b.status === 'done') ||
          (a.time ?? '99').localeCompare(b.time ?? '99'),
      ),
  )

  const unreadCount = computed(() => notifications.value.filter((n) => !n.read).length)

  function projectName(id: string): string {
    return projects.find((project) => project.id === id)?.name ?? ''
  }

  function toggleTask(id: string): void {
    toggleDone(id)
  }

  /** Tạo nhanh (Tổng quan). Trả về việc vừa tạo hoặc null nếu dữ liệu không hợp lệ. */
  function addTask(input: NewTaskInput & { assigneeId?: string | null }): Task | null {
    const r = createTask({ ...input, assigneeId: input.assigneeId === undefined ? meId.value : input.assigneeId })
    return r.ok ? r.value : null
  }

  function markNotificationRead(id: string): void {
    const item = notifications.value.find((n) => n.id === id)
    if (!item || item.read) return
    item.read = true
    if (remoteNotifications) {
      const numericId = Number(id)
      if (Number.isFinite(numericId) && numericId > 0) {
        void apiMarkNotificationRead(numericId).catch(() => undefined)
      }
    }
  }

  function markAllNotificationsRead(): void {
    for (const item of notifications.value) item.read = true
    if (remoteNotifications) {
      void apiMarkAllNotificationsRead().catch(() => undefined)
    }
  }

  function removeNotification(id: string): void {
    notifications.value = notifications.value.filter((n) => n.id !== id)
    if (remoteNotifications) {
      const numericId = Number(id)
      if (Number.isFinite(numericId) && numericId > 0) {
        void deleteNotification(numericId).catch(() => undefined)
      }
    }
  }

  return {
    tasks,
    projects,
    notifications,
    notificationsLoading,
    notificationsError,
    statusCounts,
    totalTasks,
    openTaskCount,
    completionRate,
    projectStats,
    todayTasks,
    unreadCount,
    projectName,
    toggleTask,
    addTask,
    refreshNotifications,
    markNotificationRead,
    markAllNotificationsRead,
    removeNotification,
  }
}
