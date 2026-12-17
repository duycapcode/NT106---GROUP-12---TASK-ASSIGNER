import { apiFetch } from '@/features/auth/services/api'

export interface SearchProjectHit {
  projectId: number
  name: string
  color: string
}

export interface SearchTaskHit {
  taskId: number
  projectId: number
  projectName: string
  title: string
  status: string
  priority: string
  dueDate: string | null
}

export interface SearchMemberHit {
  userId: string
  username: string
  nickname: string | null
  jobTitle: string
  avatarUrl: string | null
  projectId: number
  projectName: string
}

export interface SearchMessageHit {
  messageId: number
  projectId: number
  projectName: string
  channelId: number
  channelName: string
  authorName: string
  snippet: string
  sendAt: string
}

export interface SearchEventHit {
  eventId: number
  title: string
  startAt: string
  date: string
  color: string
  location: string
}

export interface WorkspaceSearchResult {
  query: string
  projects: SearchProjectHit[]
  tasks: SearchTaskHit[]
  members: SearchMemberHit[]
  messages: SearchMessageHit[]
  events: SearchEventHit[]
}

export function searchWorkspace(
  query: string,
  limit = 5,
  signal?: AbortSignal,
): Promise<WorkspaceSearchResult> {
  const qs = new URLSearchParams({ q: query, limit: String(limit) })
  return apiFetch(`/search?${qs.toString()}`, signal ? { signal } : {})
}
