import { mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'

import { getClient } from '@/features/auth/services/supabaseAuthService'
import { apiFetch } from '@/features/auth/services/api'
import PersonAvatar from '@/features/workspace/groups/components/PersonAvatar.vue'
import UserAvatar from '@/features/workspace/components/UserAvatar.vue'

const session = { data: { session: { access_token: 'x' } }, error: null }
const reply = (status: number, body: string) =>
  vi.stubGlobal('fetch', vi.fn(async () => new Response(body, { status })))
afterEach(() => vi.unstubAllGlobals())

describe('Lỗi máy chủ', () => {
  beforeEach(() => void vi.spyOn(getClient().auth, 'getSession').mockResolvedValue(session as never))
  it('không đưa stack trace và token ra giao diện', async () => {
    reply(500, 'System.InvalidOperationException: boom\n   at X\nAuthorization: Bearer abc')
    await expect(apiFetch('/x')).rejects.toMatchObject({ status: 500, message: expect.not.stringMatching(/Bearer|Exception/) })
  })
  it('giữ thông báo ngắn và thông báo JSON của máy chủ', async () => {
    reply(400, 'Tên nhóm đã có.')
    await expect(apiFetch('/x')).rejects.toMatchObject({ message: 'Tên nhóm đã có.' })
    reply(503, '{"detail":"AI đang bận."}')
    await expect(apiFetch('/x')).rejects.toMatchObject({ message: 'AI đang bận.' })
  })
})

describe('Ảnh đại diện hỏng', () => {
  it('hiện chữ cái đầu, có ảnh mới thì thử lại', async () => {
    const person = { id: '1', name: 'Vị Thế', color: '#000', avatar: 'a.jpg', status: 'online' }
    const w = mount(PersonAvatar, { props: { person: person as never } })
    await w.find('img').trigger('error')
    expect(w.find('img').exists()).toBe(false)
    expect(w.text()).toContain('VT')
    await w.setProps({ person: { ...person, avatar: 'b.jpg' } as never })
    expect(w.find('img').attributes('src')).toBe('b.jpg')
    const u = mount(UserAvatar, { props: { initials: 'T', src: 'a.jpg' } })
    await u.find('img').trigger('error')
    expect(u.text()).toBe('T')
  })
})
