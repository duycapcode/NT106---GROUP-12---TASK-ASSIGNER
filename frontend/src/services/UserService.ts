import { API_ORIGIN, apiFetch, apiFetchForm } from '@/features/auth/services/api'
import type { NotificationPrefs, ThemeMode } from '@/features/workspace/types'

export interface UserPreferencesDto {
  theme: ThemeMode
  accent: string
  notifications: NotificationPrefs
}

export interface UserProfileDto {
  userId: string
  username: string
  email?: string
  jobTitle: string
  avatarUrl: string | null
  preferences?: UserPreferencesDto
  updatedAt?: string
}

export interface DirectoryUser {
  userId: string
  username: string
  jobTitle?: string
  avatarUrl?: string | null
}

export function resolveAvatarUrl(path?: string | null): string | null {
  if (!path) return null
  const trimmed = path.trim()
  if (!trimmed) return null
  if (/^(https?:|data:|blob:)/i.test(trimmed)) return trimmed
  if (trimmed.startsWith('/')) return `${API_ORIGIN}${trimmed}`
  return `${API_ORIGIN}/api/users/avatars/${trimmed}`
}

export function getMyProfile(): Promise<UserProfileDto> {
  return apiFetch('/users/me')
}

export function updateMyProfile(payload: { username: string; jobTitle: string }): Promise<UserProfileDto> {
  return apiFetch('/users/me', {
    method: 'PUT',
    body: JSON.stringify(payload),
  })
}

export function updateMyPreferences(payload: UserPreferencesDto): Promise<UserProfileDto> {
  return apiFetch('/users/me/preferences', {
    method: 'PUT',
    body: JSON.stringify(payload),
  })
}

export function uploadMyAvatar(file: Blob, fileName = 'avatar.jpg'): Promise<UserProfileDto> {
  const form = new FormData()
  form.append('file', file, fileName)
  return apiFetchForm('/users/me/avatar', form)
}

export function deleteMyAvatar(): Promise<UserProfileDto> {
  return apiFetch('/users/me/avatar', { method: 'DELETE' })
}

/** Danh bạ người dùng thật qua ASP.NET Core (không có email). */
export function searchUsers(q = '', signal?: AbortSignal): Promise<DirectoryUser[]> {
  const params = new URLSearchParams({ limit: '50' })
  const keyword = q.trim()
  if (keyword) params.set('q', keyword)
  return apiFetch(`/users?${params}`, signal ? { signal } : {})
}
