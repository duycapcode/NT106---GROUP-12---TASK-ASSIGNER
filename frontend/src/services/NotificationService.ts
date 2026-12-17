import { apiFetch } from '@/features/auth/services/api'
import type { NotificationKind } from '@/features/workspace/types'

export interface NotificationDto {
  id: number
  kind: NotificationKind
  title: string
  body: string
  read: boolean
  createdAt: string
  readAt: string | null
  projectId: number | null
  projectName: string | null
  channelId: number | null
  messageId: number | null
  taskId: number | null
  eventId: number | null
  eventDate: string | null
  actorUserId: string | null
  actorUsername: string | null
}

export interface NotificationsResponse {
  items: NotificationDto[]
  unreadCount: number
}

export function getNotifications(
  params?: { limit?: number; unreadOnly?: boolean },
  signal?: AbortSignal,
): Promise<NotificationsResponse> {
  const query = new URLSearchParams()
  if (params?.limit != null) query.set('limit', String(params.limit))
  if (params?.unreadOnly) query.set('unreadOnly', 'true')
  const qs = query.toString()
  return apiFetch(`/notifications${qs ? `?${qs}` : ''}`, signal ? { signal } : {})
}

export function markNotificationRead(id: number): Promise<{ id: number; read: boolean; unreadCount: number }> {
  return apiFetch(`/notifications/${id}/read`, { method: 'PATCH' })
}

export function markAllNotificationsRead(): Promise<{ updated: number; unreadCount: number }> {
  return apiFetch('/notifications/read-all', { method: 'POST' })
}

export function deleteNotification(id: number): Promise<{ unreadCount: number }> {
  return apiFetch(`/notifications/${id}`, { method: 'DELETE' })
}
