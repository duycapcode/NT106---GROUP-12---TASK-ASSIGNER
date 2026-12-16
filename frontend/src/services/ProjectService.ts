import { apiFetch } from '@/features/auth/services/api'

export interface ProjectSummary {
  projectId: number
  name: string
  description: string | null
  color: string
  isPublic?: boolean
  role: string | null
}

export interface ProjectDetail {
  projectId: number
  name: string
  description: string | null
  color: string
  isPublic?: boolean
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

export function leaveProject(id: number, signal: AbortSignal): Promise<null> {
  return apiFetch(`/projects/${id}/members/me`, { method: 'DELETE', signal })
}

export function deleteProject(id: number, signal: AbortSignal): Promise<null> {
  return apiFetch(`/projects/${id}`, { method: 'DELETE', signal })
}

export type ProjectSettings = {
  name: string
  description: string
  color: string
  isPublic: boolean
}

export function saveProjectSettings(
  id: number, settings: ProjectSettings,
): Promise<ProjectSettings & { projectId: number }> {
  return apiFetch(`/projects/${id}/settings`, {
    method: 'PUT',
    body: JSON.stringify({
      name: settings.name,
      description: settings.description,
      color: settings.color,
      isPublic: settings.isPublic,
    }),
  })
}

export interface CreateProjectRequest {
  name: string
  description?: string
  color?: string
  isPublic?: boolean
  memberIds?: string[]
}

export interface AddProjectMembersResult {
  projectId: number
  added: number
  members: ProjectDetail['members']
}

export function addProjectMembers(projectId: number, userIds: string[]): Promise<AddProjectMembersResult> {
  return apiFetch(`/projects/${projectId}/members`, {
    method: 'POST',
    body: JSON.stringify({ userIds }),
  })
}

export interface PublicProjectSummary {
  projectId: number
  name: string
  description: string
  color: string
  memberCount: number
  joined: boolean
}

export function getMyProjects(): Promise<ProjectSummary[]> {
  return apiFetch('/projects')
}

export function getPublicProjects(signal?: AbortSignal): Promise<PublicProjectSummary[]> {
  return apiFetch('/projects/public', signal ? { signal } : {})
}

export function joinPublicProject(id: number): Promise<JoinProjectInviteResult> {
  return apiFetch(`/projects/${id}/join`, { method: 'POST' })
}

export function getProject(id: number): Promise<ProjectDetail> {
  return apiFetch(`/projects/${id}`)
}

export function createProject(data: CreateProjectRequest): Promise<{
  projectId: number
  name: string
  channelId: number
  isPublic?: boolean
}> {
  return apiFetch('/projects', {
    method: 'POST',
    body: JSON.stringify({
      ...data,
      template: 'blank',
      memberIds: data.memberIds ?? []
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
  createdAt?: string
  expiresAt: string | null
  maxUses: number | null
}

export interface ProjectInviteItem {
  inviteId: number
  code: string
  createdBy: string | null
  createdByUsername: string
  createdAt: string
  expiresAt: string | null
  maxUses: number | null
  uses: number
}

export interface JoinProjectInviteResult {
  projectId: number
  alreadyMember: boolean
}

export function getProjectInvites(projectId: number, signal?: AbortSignal): Promise<ProjectInviteItem[]> {
  return apiFetch(`/projects/${projectId}/invites`, signal ? { signal } : {})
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

export function revokeProjectInvite(projectId: number, code: string): Promise<null> {
  return apiFetch(`/projects/${projectId}/invites/${encodeURIComponent(code)}`, {
    method: 'DELETE',
  })
}

export interface InvitePreview {
  projectId: number
  name: string
  description: string
  color: string
  memberCount: number
  alreadyMember: boolean
  expiresAt: string | null
}

export function getInvitePreview(code: string, signal?: AbortSignal): Promise<InvitePreview> {
  return apiFetch(`/invites/${encodeURIComponent(code)}`, signal ? { signal } : {})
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