import { apiFetch } from '@/features/auth/services/api'

export interface ProjectSummary {
  projectId: number
  name: string
  description: string | null
  color: string
  role: string | null
}

export interface ProjectDetail {
  projectId: number
  name: string
  description: string | null
  color: string
  createdAt: string | null
  members: {
    userId: string
    username: string
    role: string | null
  }[]
  channels: {
    channelId: number
    name: string
    type: string
  }[]
}

export interface CreateProjectRequest {
  name: string
  description?: string
  color?: string
}

export function getMyProjects(): Promise<ProjectSummary[]> {
  return apiFetch('/projects')
}

export function getProject(id: number): Promise<ProjectDetail> {
  return apiFetch(`/projects/${id}`)
}

export function createProject(data: CreateProjectRequest): Promise<{
  projectId: number
  name: string
  channelId: number
}> {
  return apiFetch('/projects', {
    method: 'POST',
    body: JSON.stringify({
      ...data,
      template: 'blank',
      memberIds: []
    })
  })
}

export interface CreateProjectInviteRequest {
  hours: number | null
  maxUses: number | null
}

export interface CreateProjectInviteResult {
  inviteId: number
  projectId: number
  code: string
  expiresAt: string | null
  maxUses: number | null
}

export interface JoinProjectInviteResult {
  projectId: number
  alreadyMember: boolean
}

export function createProjectInvite(
  projectId: number,
  data: CreateProjectInviteRequest
): Promise<CreateProjectInviteResult> {
  return apiFetch(`/projects/${projectId}/invites`, {
    method: 'POST',
    body: JSON.stringify(data)
  })
}

export function joinProjectInvite(code: string): Promise<JoinProjectInviteResult> {
  return apiFetch('/invites/join', {
    method: 'POST',
    body: JSON.stringify({ code })
  })
}

export interface ChannelMessageDto {
  messageId: number
  projectId: number
  channelId: number
  authorId: string
  authorUsername: string
  content: string
  sendAt: string
  clientRequestId: string | null
}

export function getChannelMessages(
  projectId: number, channelId: number, signal: AbortSignal
): Promise<ChannelMessageDto[]> {
  return apiFetch(`/projects/${projectId}/channels/${channelId}/messages`, { signal })
}

export function postChannelMessage(
  projectId: number, channelId: number,
  data: { content: string; clientRequestId: string }
): Promise<ChannelMessageDto> {
  return apiFetch(`/projects/${projectId}/channels/${channelId}/messages`, {
    method: 'POST',
    body: JSON.stringify(data)
  })
}