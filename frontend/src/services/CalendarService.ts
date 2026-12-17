import { apiFetch } from '@/features/auth/services/api'
import type { ChannelMessageDto } from '@/services/ProjectService'

export interface CalendarEventMemberDto {
  userId: string
  username: string
}

export interface CalendarEventDto {
  eventId: number
  title: string
  startAt: string
  endAt: string
  timezone: string
  color: string
  description: string
  location: string
  createdByUserId: string
  createdByUsername: string
  projectId: number | null
  hasLinkedProject: boolean
  canEdit: boolean
  members: CalendarEventMemberDto[]
  createdAt: string
  updatedAt: string
}

export interface CalendarEventMutationResponse {
  event: CalendarEventDto
  addedToGroup: number
  skippedBanned: number
  groupSyncMessage?: string | null
}

export interface CreateEventGroupResponse {
  event: CalendarEventDto
  projectId: number
  channelId: number
}

export interface ShareCalendarEventResult {
  channelId: number
  channelName: string
  message: ChannelMessageDto
}

export interface CreateCalendarEventBody {
  title: string
  startAt: string
  endAt: string
  timezone: string
  color: string
  description: string
  location: string
  memberIds: string[]
  createGroup: boolean
}

export interface UpdateCalendarEventBody {
  title: string
  startAt: string
  endAt: string
  timezone: string
  color: string
  description: string
  location: string
  memberIds: string[]
}

export function getCalendarEvents(
  params?: { from?: string; to?: string },
  signal?: AbortSignal,
): Promise<CalendarEventDto[]> {
  const query = new URLSearchParams()
  if (params?.from) query.set('from', params.from)
  if (params?.to) query.set('to', params.to)
  const qs = query.toString()
  return apiFetch(`/calendar/events${qs ? `?${qs}` : ''}`, signal ? { signal } : {})
}

export function createCalendarEvent(body: CreateCalendarEventBody): Promise<CalendarEventMutationResponse> {
  return apiFetch('/calendar/events', {
    method: 'POST',
    body: JSON.stringify(body),
  })
}

export function updateCalendarEvent(
  eventId: number,
  body: UpdateCalendarEventBody,
): Promise<CalendarEventMutationResponse> {
  return apiFetch(`/calendar/events/${eventId}`, {
    method: 'PUT',
    body: JSON.stringify(body),
  })
}

export function createGroupForCalendarEvent(eventId: number): Promise<CreateEventGroupResponse> {
  return apiFetch(`/calendar/events/${eventId}/group`, {
    method: 'POST',
  })
}

export function shareCalendarEvent(
  eventId: number,
  body?: { channelId?: number; note?: string },
): Promise<ShareCalendarEventResult> {
  return apiFetch(`/calendar/events/${eventId}/share`, {
    method: 'POST',
    body: JSON.stringify(body ?? {}),
  })
}

export function deleteCalendarEvent(eventId: number): Promise<null> {
  return apiFetch(`/calendar/events/${eventId}`, {
    method: 'DELETE',
  })
}
