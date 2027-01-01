import { beforeEach, expect, it, vi } from 'vitest'
import { ref } from 'vue'
import type { ChatRealtimeEvent } from '@/services/ChatRealtimeService'
import type { NotificationDto } from '@/services/NotificationService'

const h = vi.hoisted(() => ({
  announce: vi.fn(),
  getNotifications: vi.fn(),
  emit: (_ev: unknown) => undefined as void,
}))

vi.mock('@/features/workspace/composables/deviceNotify', () => ({ announce: h.announce }))
vi.mock('@/features/auth/composables/useAuth', () => {
  const auth = { user: ref({ id: 'u-1', username: 'a' }), isGuest: ref(false) }
  return { useAuth: () => auth, restoreSession: async () => undefined }
})
vi.mock('@/services/ChatRealtimeService', () => ({
  chatRealtime: { on: (fn: (ev: ChatRealtimeEvent) => void) => (h.emit = fn as never), connect: vi.fn(), disconnect: vi.fn(), invoke: vi.fn() },
}))
vi.mock('@/services/NotificationService', () => ({
  getNotifications: h.getNotifications,
  markNotificationRead: vi.fn(),
  markAllNotificationsRead: vi.fn(),
  deleteNotification: vi.fn(),
}))

import { refreshNotifications, useWorkspace } from '@/features/workspace/composables/useWorkspace'

const dto = (id: number): NotificationDto => ({
  id, kind: 'due_reminder', title: 'Đến hạn hôm nay', body: 'Ôn DSA', read: false, createdAt: '2026-12-29T01:00:00Z', readAt: null,
  projectId: 1, projectName: 'CNtest', channelId: null, messageId: null, taskId: 7, eventId: null, eventDate: null,
  actorUserId: null, actorUsername: null,
})
const announced = () => h.announce.mock.calls.map(([items]) => items.map((n: { id: string }) => n.id))

beforeEach(() => {
  h.getNotifications.mockResolvedValue({ items: [dto(1)], unreadCount: 1 })
})

it('báo lên máy cả nhắc hạn lấy từ danh sách lẫn thông báo realtime', async () => {
  useWorkspace()
  await refreshNotifications(true)
  expect(announced().at(-1)).toEqual(['1'])
  h.emit({ type: 'NotificationCreated', notification: dto(2) })
  expect(announced().at(-1)).toEqual(['2'])
})
