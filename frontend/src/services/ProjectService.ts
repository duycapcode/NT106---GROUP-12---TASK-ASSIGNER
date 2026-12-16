import { apiFetch } from '@/features/auth/services/api'
import type { GroupTemplate, JoinMethod, Permission } from '@/features/workspace/groups/types'

export interface ProjectSummary {
  projectId: number
  name: string
  description: string | null
  color: string
  isPublic?: boolean
  role: string | null
}

export interface ProjectRoleDto {
  roleId: number
  name: string
  color: string
  permissions: Permission[]
  hoist: boolean
  mentionable: boolean
  isDefault: boolean
  isManaged: boolean
  position: number
}

export interface ChannelCategoryDto {
  categoryId: number
  name: string
  position: number
}

export interface ProjectChannelDto {
  channelId: number
  name: string
  type: string
  categoryId?: number | null
  topic?: string
  isPrivate?: boolean
  allowedRoleIds?: number[]
  aiAccess?: boolean
  position?: number
}

export interface ProjectMemberDto {
  userId: string
  username: string
  role: string | null
  roleIds?: number[]
  joinedAt?: string | null
  joinedVia?: JoinMethod | string | null
  nickname?: string | null
  timeoutUntil?: string | null
}

export interface ProjectAutomodDto {
  enabled: boolean
  blockLinks: boolean
  maxMentions: number
  blockedWords: string[]
}

export interface ProjectBanDto {
  userId: string
  username?: string
  reason: string
  bannedAt: string
  bannedBy: string | null
  bannedByUsername?: string
}

export interface ProjectAuditLogDto {
  auditId: number
  actorId: string | null
  actorUsername: string
  action: string
  target: string
  icon: string
  createdAt: string
}

export interface ProjectDetail {
  projectId: number
  name: string
  description: string | null
  color: string
  isPublic?: boolean
  createdAt: string | null
  ownerId?: string | null
  automod?: ProjectAutomodDto
  roles?: ProjectRoleDto[]
  categories?: ChannelCategoryDto[]
  members: ProjectMemberDto[]
  channels: ProjectChannelDto[]
  bans?: ProjectBanDto[]
  auditLog?: ProjectAuditLogDto[]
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
  template?: GroupTemplate
  isPublic?: boolean
  memberIds?: string[]
}

export interface AddProjectMembersResult {
  projectId: number
  added: number
  members: ProjectMemberDto[]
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
      template: data.template ?? 'blank',
      memberIds: data.memberIds ?? []
    })
  })
}

/* ----- Vai trò & phân quyền ----- */

export function createProjectRole(
  projectId: number,
  data: { name?: string; color?: string; permissions?: Permission[]; hoist?: boolean; mentionable?: boolean },
): Promise<ProjectRoleDto> {
  return apiFetch(`/projects/${projectId}/roles`, {
    method: 'POST',
    body: JSON.stringify(data),
  })
}

export function updateProjectRole(
  projectId: number,
  roleId: number,
  data: { name: string; color: string; permissions: Permission[]; hoist: boolean; mentionable: boolean },
): Promise<ProjectRoleDto> {
  return apiFetch(`/projects/${projectId}/roles/${roleId}`, {
    method: 'PUT',
    body: JSON.stringify(data),
  })
}

export function moveProjectRole(projectId: number, roleId: number, direction: -1 | 1): Promise<ProjectRoleDto[]> {
  return apiFetch(`/projects/${projectId}/roles/${roleId}/move`, {
    method: 'POST',
    body: JSON.stringify({ direction }),
  })
}

export function deleteProjectRole(projectId: number, roleId: number): Promise<null> {
  return apiFetch(`/projects/${projectId}/roles/${roleId}`, {
    method: 'DELETE',
  })
}

export function assignMemberRole(projectId: number, roleId: number, userId: string): Promise<{ assigned: boolean }> {
  return apiFetch(`/projects/${projectId}/roles/${roleId}/members/${encodeURIComponent(userId)}`, {
    method: 'PUT',
  })
}

export function removeMemberRole(projectId: number, roleId: number, userId: string): Promise<null> {
  return apiFetch(`/projects/${projectId}/roles/${roleId}/members/${encodeURIComponent(userId)}`, {
    method: 'DELETE',
  })
}

/* ----- Danh mục & kênh ----- */

export function createProjectCategory(projectId: number, name: string): Promise<ChannelCategoryDto> {
  return apiFetch(`/projects/${projectId}/categories`, {
    method: 'POST',
    body: JSON.stringify({ name }),
  })
}

export function createProjectChannel(
  projectId: number,
  data: {
    name: string
    type: string
    categoryId: number | null
    topic?: string
    isPrivate?: boolean
    allowedRoleIds?: number[]
    aiAccess?: boolean
  },
): Promise<ProjectChannelDto> {
  return apiFetch(`/projects/${projectId}/channels`, {
    method: 'POST',
    body: JSON.stringify(data),
  })
}

export function updateProjectChannel(
  projectId: number,
  channelId: number,
  data: {
    name?: string
    topic?: string
    isPrivate?: boolean
    allowedRoleIds?: number[]
    aiAccess?: boolean
    categoryId?: number | null
  },
): Promise<ProjectChannelDto> {
  return apiFetch(`/projects/${projectId}/channels/${channelId}`, {
    method: 'PUT',
    body: JSON.stringify(data),
  })
}

export function deleteProjectChannel(projectId: number, channelId: number): Promise<null> {
  return apiFetch(`/projects/${projectId}/channels/${channelId}`, {
    method: 'DELETE',
  })
}

/* ----- Thành viên, kiểm duyệt & nhật ký ----- */

export function updateMemberNickname(
  projectId: number,
  userId: string,
  nickname: string,
): Promise<{ userId: string; nickname: string | null }> {
  return apiFetch(`/projects/${projectId}/members/${encodeURIComponent(userId)}/nickname`, {
    method: 'PUT',
    body: JSON.stringify({ nickname }),
  })
}

export function updateMemberTimeout(
  projectId: number,
  userId: string,
  minutes: number,
): Promise<{ userId: string; timeoutUntil: string | null }> {
  return apiFetch(`/projects/${projectId}/members/${encodeURIComponent(userId)}/timeout`, {
    method: 'PUT',
    body: JSON.stringify({ minutes }),
  })
}

export function kickProjectMember(projectId: number, userId: string): Promise<null> {
  return apiFetch(`/projects/${projectId}/members/${encodeURIComponent(userId)}`, {
    method: 'DELETE',
  })
}

export function getProjectBans(projectId: number, signal?: AbortSignal): Promise<ProjectBanDto[]> {
  return apiFetch(`/projects/${projectId}/bans`, signal ? { signal } : {})
}

export function banProjectMember(projectId: number, userId: string, reason = ''): Promise<ProjectBanDto> {
  return apiFetch(`/projects/${projectId}/bans`, {
    method: 'POST',
    body: JSON.stringify({ userId, reason }),
  })
}

export function unbanProjectMember(projectId: number, userId: string): Promise<null> {
  return apiFetch(`/projects/${projectId}/bans/${encodeURIComponent(userId)}`, {
    method: 'DELETE',
  })
}

export function updateProjectAutomod(
  projectId: number,
  data: ProjectAutomodDto,
): Promise<ProjectAutomodDto> {
  return apiFetch(`/projects/${projectId}/automod`, {
    method: 'PUT',
    body: JSON.stringify(data),
  })
}

export function getProjectAuditLogs(
  projectId: number,
  signal?: AbortSignal,
): Promise<ProjectAuditLogDto[]> {
  return apiFetch(`/projects/${projectId}/audit-logs`, signal ? { signal } : {})
}

/* ----- Lời mời ----- */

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

/* ----- Tin nhắn kênh ----- */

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
