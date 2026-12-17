import { beforeEach, describe, expect, it, vi } from 'vitest'
import { useAuth } from '@/features/auth/composables/useAuth'
import { usePreferences } from '@/features/workspace/composables/usePreferences'
import { useProfile } from '@/features/workspace/composables/useProfile'
import {
  deleteMyAvatar,
  getMyProfile,
  updateMyPreferences,
  updateMyProfile,
  uploadMyAvatar,
} from '@/services/UserService'

vi.mock('@/features/auth/composables/useAuth', async () => {
  const { ref } = await import('vue')
  const user = ref<{ id: string; username: string } | null>({ id: 'profile-test', username: 'Auth name' })
  const isGuest = ref(false)
  return {
    useAuth: () => ({ user, isGuest }),
    restoreSession: async () => undefined,
  }
})

vi.mock('@/services/UserService', async (importOriginal) => {
  const actual = await importOriginal<typeof import('@/services/UserService')>()
  return {
    ...actual,
    getMyProfile: vi.fn(),
    updateMyProfile: vi.fn(),
    updateMyPreferences: vi.fn(),
    uploadMyAvatar: vi.fn(),
    deleteMyAvatar: vi.fn(),
  }
})

let sequence = 0
let userId: string
const draft = { displayName: ' New name ', jobTitle: ' Developer ' }

beforeEach(() => {
  vi.resetAllMocks()
  localStorage.clear()
  userId = `profile-test-${++sequence}`
  useAuth().isGuest.value = false
  useAuth().user.value = { id: userId, username: 'Auth name' }
})

describe('Account profile and preferences', () => {
  it('refresh syncs displayName, jobTitle, avatar and preferences across consumers', async () => {
    const first = useProfile()
    const second = useProfile()
    const prefsStore = usePreferences()
    first.update({ displayName: 'Cached name' })
    vi.mocked(getMyProfile).mockResolvedValue({
      userId,
      username: 'Database name',
      jobTitle: 'Tech Lead',
      avatarUrl: '/api/users/avatars/pic.jpg',
      preferences: {
        theme: 'light',
        accent: '#60a5fa',
        notifications: { taskReminders: false, mentions: true },
      },
    })

    await first.refresh()

    expect(first.profile.value.displayName).toBe('Database name')
    expect(second.profile.value.displayName).toBe('Database name')
    expect(first.profile.value.jobTitle).toBe('Tech Lead')
    expect(first.profile.value.avatar).toBe('http://localhost:7000/api/users/avatars/pic.jpg')
    expect(prefsStore.prefs.value).toEqual({
      theme: 'light',
      accent: '#60a5fa',
      notifications: { taskReminders: false, mentions: true },
    })
    expect(JSON.parse(localStorage.getItem('taskflow:profiles')!)[userId].displayName).toBe('Database name')
  })

  it('saves trimmed displayName and jobTitle confirmed by API', async () => {
    const profile = useProfile()
    vi.mocked(updateMyProfile).mockResolvedValue({
      userId,
      username: 'Confirmed name',
      jobTitle: 'Developer',
      avatarUrl: null,
    })

    await profile.save(draft)

    expect(updateMyProfile).toHaveBeenCalledWith({ username: 'New name', jobTitle: 'Developer' })
    expect(profile.profile.value.displayName).toBe('Confirmed name')
    expect(profile.profile.value.jobTitle).toBe('Developer')
    expect(JSON.parse(localStorage.getItem('taskflow:profiles')!)[userId].displayName).toBe('Confirmed name')
  })

  it('keeps previous name and cache when API rejects profile save', async () => {
    const profile = useProfile()
    profile.update({ displayName: 'Previous name', jobTitle: 'QA' })
    const cached = localStorage.getItem('taskflow:profiles')
    vi.mocked(updateMyProfile).mockRejectedValue(new Error('Permission denied'))

    await expect(profile.save(draft)).rejects.toThrow('Permission denied')

    expect(profile.profile.value.displayName).toBe('Previous name')
    expect(profile.profile.value.jobTitle).toBe('QA')
    expect(localStorage.getItem('taskflow:profiles')).toBe(cached)
  })

  it('does not let an old pending read overwrite a newly saved profile', async () => {
    let resolveRead!: (value: Awaited<ReturnType<typeof getMyProfile>>) => void
    vi.mocked(getMyProfile).mockReturnValue(new Promise((resolve) => { resolveRead = resolve }))
    vi.mocked(updateMyProfile).mockResolvedValue({
      userId,
      username: 'New name',
      jobTitle: 'Developer',
      avatarUrl: null,
    })
    const profile = useProfile()

    const pendingRefresh = profile.refresh()
    await profile.save(draft)
    resolveRead({ userId, username: 'Old database name', jobTitle: 'Old role', avatarUrl: null })
    await pendingRefresh

    expect(profile.profile.value.displayName).toBe('New name')
    expect(JSON.parse(localStorage.getItem('taskflow:profiles')!)[userId].displayName).toBe('New name')
  })

  it('uploads and deletes avatar via API for authenticated members', async () => {
    const profile = useProfile()
    const blob = new Blob(['fake-jpg'], { type: 'image/jpeg' })
    vi.mocked(uploadMyAvatar).mockResolvedValue({
      userId,
      username: 'Auth name',
      jobTitle: '',
      avatarUrl: '/api/users/avatars/u1.jpg',
    })
    vi.mocked(deleteMyAvatar).mockResolvedValue({
      userId,
      username: 'Auth name',
      jobTitle: '',
      avatarUrl: null,
    })

    await profile.saveAvatar(blob, 'avatar.jpg')
    expect(uploadMyAvatar).toHaveBeenCalledWith(blob, 'avatar.jpg')
    expect(profile.profile.value.avatar).toBe('http://localhost:7000/api/users/avatars/u1.jpg')

    await profile.saveAvatar(null)
    expect(deleteMyAvatar).toHaveBeenCalled()
    expect(profile.profile.value.avatar).toBeNull()
  })

  it('isolates preferences per account, saves to API, and resets on logout', async () => {
    const prefsStore = usePreferences()
    const nextPrefs = {
      theme: 'light' as const,
      accent: '#2bb5a0',
      notifications: { taskReminders: false, mentions: true },
    }
    vi.mocked(updateMyPreferences).mockResolvedValue({
      userId,
      username: 'Auth name',
      jobTitle: '',
      avatarUrl: null,
      preferences: nextPrefs,
    })

    await prefsStore.save(nextPrefs)
    expect(updateMyPreferences).toHaveBeenCalledWith(nextPrefs)
    expect(prefsStore.prefs.value).toEqual(nextPrefs)
    expect(JSON.parse(localStorage.getItem(`taskflow:preferences:${userId}`)!)).toEqual(nextPrefs)

    useAuth().user.value = null
    expect(prefsStore.prefs.value.theme).toBe('dark')

    useAuth().user.value = { id: `${userId}-other`, username: 'Other' }
    expect(prefsStore.prefs.value.theme).toBe('dark')

    useAuth().user.value = { id: userId, username: 'Auth name' }
    expect(prefsStore.prefs.value).toEqual(nextPrefs)
  })
})
