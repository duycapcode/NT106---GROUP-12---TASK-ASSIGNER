import { beforeEach, describe, expect, it, vi } from 'vitest'
import { useAuth } from '@/features/auth/composables/useAuth'
import { attention, myPriorities } from '@/features/workspace/composables/useInsights'
import { __resetNotifications, useWorkspace } from '@/features/workspace/composables/useWorkspace'
import { dayFromToday } from '@/features/workspace/tasks/taskFormat'
import type { Task } from '@/features/workspace/types'
import {
  deleteNotification,
  getNotifications,
  markAllNotificationsRead,
  markNotificationRead,
  type NotificationDto,
} from '@/services/NotificationService'
import type { ChatRealtimeEvent } from '@/services/ChatRealtimeService'

const listeners = new Set<(ev: ChatRealtimeEvent) => void>()

vi.mock('@/features/auth/composables/useAuth', async () => {
  const { ref } = await import('vue')
  const user = ref<{ id: string; username: string } | null>({ id: 'guest', username: 'Khách' })
  const isGuest = ref(true)
  return {
    useAuth: () => ({ user, isGuest }),
    restoreSession: async () => undefined,
  }
})

vi.mock('@/services/ChatRealtimeService', () => ({
  chatRealtime: {
    on: (fn: (ev: ChatRealtimeEvent) => void) => {
      listeners.add(fn)
      return () => listeners.delete(fn)
    },
    connect: vi.fn(),
    disconnect: vi.fn(),
    invoke: vi.fn(),
  },
}))

vi.mock('@/services/NotificationService', () => ({
  getNotifications: vi.fn(),
  markNotificationRead: vi.fn(),
  markAllNotificationsRead: vi.fn(),
  deleteNotification: vi.fn(),
}))

function emitRealtime(ev: ChatRealtimeEvent): void {
  for (const fn of listeners) fn(ev)
}

function makeTask(overrides: Partial<Task>): Task {
  return {
    id: 't-1',
    key: 1,
    title: 'Công việc',
    description: '',
    projectId: 'p-1',
    status: 'todo',
    priority: 'medium',
    due: '',
    labels: [],
    assigneeId: 'u-1',
    reviewerId: null,
    subtasks: [],
    comments: [],
    activity: [],
    createdAt: '2026-12-01T00:00:00.000Z',
    completedAt: null,
    order: 0,
    ...overrides,
  }
}

beforeEach(() => {
  vi.resetAllMocks()
  localStorage.clear()
  useAuth().isGuest.value = true
  useAuth().user.value = { id: 'guest', username: 'Khách' }
  __resetNotifications()
})

describe('Thông báo & Tổng hợp Bước 12', () => {
  it('chế độ Khách không còn Tổng kết tuần và hỗ trợ đọc/xóa cục bộ', () => {
    const ws = useWorkspace()
    expect(ws.notifications.value.some((n) => n.title.includes('Tổng kết tuần'))).toBe(false)
    expect(getNotifications).not.toHaveBeenCalled()

    const beforeUnread = ws.unreadCount.value
    expect(beforeUnread).toBeGreaterThan(0)
    const firstUnread = ws.notifications.value.find((n) => !n.read)!
    ws.markNotificationRead(firstUnread.id)
    expect(ws.unreadCount.value).toBe(beforeUnread - 1)

    ws.markAllNotificationsRead()
    expect(ws.unreadCount.value).toBe(0)

    const totalBefore = ws.notifications.value.length
    ws.removeNotification(firstUnread.id)
    expect(ws.notifications.value).toHaveLength(totalBefore - 1)
    expect(markNotificationRead).not.toHaveBeenCalled()
    expect(markAllNotificationsRead).not.toHaveBeenCalled()
    expect(deleteNotification).not.toHaveBeenCalled()
  })

  it('tài khoản thật nạp API, nhận SignalR NotificationCreated/Read và dọn khi đổi tài khoản', async () => {
    const dto1: NotificationDto = {
      id: 101,
      kind: 'mention',
      title: 'An đã nhắc đến bạn trong #chung',
      body: '@Minh xem giúp nhé',
      read: false,
      createdAt: '2026-12-17T10:00:00.000Z',
      readAt: null,
      projectId: 5,
      projectName: 'Nhóm A',
      channelId: 9,
      messageId: 77,
      taskId: null,
      eventId: null,
      eventDate: null,
      actorUserId: 'u-an',
      actorUsername: 'An',
    }
    vi.mocked(getNotifications).mockResolvedValue({ items: [dto1], unreadCount: 1 })
    vi.mocked(markNotificationRead).mockResolvedValue({ id: 101, read: true, unreadCount: 0 })
    vi.mocked(markAllNotificationsRead).mockResolvedValue({ updated: 1, unreadCount: 0 })
    vi.mocked(deleteNotification).mockResolvedValue({ unreadCount: 0 })

    const ws = useWorkspace()
    useAuth().isGuest.value = false
    useAuth().user.value = { id: 'u-minh', username: 'Minh' }

    await vi.waitFor(() => {
      expect(getNotifications).toHaveBeenCalledTimes(1)
      expect(ws.notifications.value).toHaveLength(1)
    })
    expect(ws.unreadCount.value).toBe(1)

    const dto2: NotificationDto = {
      ...dto1,
      id: 102,
      kind: 'task',
      title: 'Bạn được giao công việc mới',
      body: 'Kiểm thử API — Cần làm',
      projectId: 5,
      channelId: null,
      messageId: null,
      taskId: 42,
    }
    emitRealtime({ type: 'NotificationCreated', notification: dto2 })
    // Gửi trùng id 102 phải không nhân đôi
    emitRealtime({ type: 'NotificationCreated', notification: dto2 })

    expect(ws.notifications.value).toHaveLength(2)
    expect(ws.notifications.value[0].id).toBe('102')
    expect(ws.unreadCount.value).toBe(2)

    emitRealtime({ type: 'NotificationsRead', notificationId: 101, all: false })
    expect(ws.notifications.value.find((n) => n.id === '101')?.read).toBe(true)
    expect(ws.unreadCount.value).toBe(1)

    emitRealtime({ type: 'NotificationsRead', all: true })
    expect(ws.unreadCount.value).toBe(0)

    // Đổi sang tài khoản khác phải xóa sạch danh sách cũ ngay lập tức
    vi.mocked(getNotifications).mockResolvedValueOnce({ items: [], unreadCount: 0 })
    useAuth().user.value = { id: 'u-khac', username: 'Khác' }
    expect(ws.notifications.value).toEqual([])
    await vi.waitFor(() => {
      expect(getNotifications).toHaveBeenCalledTimes(2)
    })
  })

  it('xếp việc chưa đặt hạn sau việc có hạn trong myPriorities và attention', () => {
    const noDue = makeTask({ id: 't-nodue', key: 1, due: '', status: 'review', reviewerId: 'u-1', assigneeId: 'u-2' })
    const tomorrow = makeTask({ id: 't-soon', key: 2, due: dayFromToday(1), status: 'review', reviewerId: 'u-1', assigneeId: 'u-2' })
    const today = makeTask({ id: 't-today', key: 3, due: dayFromToday(0), status: 'doing', assigneeId: 'u-1' })

    const prios = myPriorities([noDue, tomorrow, today], 'u-1')
    expect(prios.map((t) => t.id)).toEqual(['t-soon', 't-nodue', 't-today'])

    const att = attention([noDue, tomorrow, today], 'u-1')
    expect(att.map((i) => i.task.id)).toEqual(['t-today', 't-soon', 't-nodue'])
  })
})
