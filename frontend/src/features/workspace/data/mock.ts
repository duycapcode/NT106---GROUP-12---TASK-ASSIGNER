import type { AppNotification } from '../types'

/**
 * Dữ liệu mẫu cho chế độ Khách và unit test.
 */
export function createMockNotifications(): AppNotification[] {
  const ago = (minutes: number) => new Date(Date.now() - minutes * 60_000).toISOString()
  return [
    {
      id: 'n1',
      kind: 'due_reminder',
      title: 'Sắp đến hạn',
      body: '“Hoàn thiện luồng giới thiệu” bắt đầu lúc 09:30.',
      at: ago(20),
      read: false,
    },
    {
      id: 'n2',
      kind: 'comment',
      title: 'Bình luận mới',
      body: 'Minh đã bình luận trong “Thiết kế UI/UX”.',
      at: ago(95),
      read: false,
    },
    {
      id: 'n3',
      kind: 'mention',
      title: 'Lan Anh đã nhắc đến bạn trong #chung',
      body: '@Khách xem giúp mình phần giao diện tổng quan nhé.',
      at: ago(60 * 5),
      read: true,
    },
  ]
}
