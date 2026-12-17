import { describe, expect, it, vi } from 'vitest'

// Tài khoản thật (không phải Khách): useGroups tải nhóm từ máy chủ ngay khi nạp file
// (watch(meId, load, { immediate: true })). Phần AI nối vào load() không được làm hỏng việc này.
const getMyProjects = vi.fn(async () => [])
const getAiBot = vi.fn(async () => null)

vi.mock('@/features/auth/composables/useAuth', async () => {
  const { ref } = await import('vue')
  return {
    useAuth: () => ({ user: ref({ id: 'u-real', username: 'Thật' }), isGuest: ref(false) }),
    restoreSession: async () => undefined,
  }
})
vi.mock('@/services/ProjectService', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/services/ProjectService')>()),
  getMyProjects,
}))
vi.mock('@/services/ChatRealtimeService', () => ({
  chatRealtime: { connect: vi.fn(), disconnect: vi.fn(), on: vi.fn(), invoke: vi.fn(async () => undefined) },
}))
vi.mock('@/features/workspace/groups/groupAiService', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/features/workspace/groups/groupAiService')>()),
  getAiBot,
}))

describe('Tải nhóm bằng tài khoản thật khi có phần AI', () => {
  it('gọi API lấy nhóm và id bot ngay khi nạp useGroups', async () => {
    await import('@/features/workspace/groups/useGroups')
    await vi.waitFor(() => expect(getMyProjects).toHaveBeenCalled())
    expect(getAiBot).toHaveBeenCalled()
  })
})
