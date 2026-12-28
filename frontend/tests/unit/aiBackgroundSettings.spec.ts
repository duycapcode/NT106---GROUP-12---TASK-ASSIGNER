import { flushPromises, mount } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import AiBackgroundSettings from '@/features/workspace/groups/settings/AiBackgroundSettings.vue'
import { apiFetch } from '@/features/auth/services/api'

vi.mock('@/features/auth/services/api', () => ({ apiFetch: vi.fn() }))
const api = vi.mocked(apiFetch)
const open = async (groupId: string, canManage = true) => {
  const w = mount(AiBackgroundSettings, { props: { groupId, canManage } })
  await flushPromises()
  return w
}
const off = { deadlineDigest: false, digestHour: 8 }

describe('công tắc nhắc hạn mỗi sáng của nhóm', () => {
  beforeEach(() => api.mockReset())

  it('bật nhắc hạn thì lưu lên máy chủ; không còn công tắc AI phân tích', async () => {
    api.mockResolvedValueOnce(off).mockResolvedValueOnce({ ...off, deadlineDigest: true })
    const w = await open('12')
    expect(w.find('[data-test="ai-auto-analyze"]').exists()).toBe(false)
    const input = w.find('[data-test="ai-deadline-digest"]')
    const target = input.element.matches('button,input') ? input : input.find('button,input')
    await target.trigger('click')
    await flushPromises()
    expect(api).toHaveBeenLastCalledWith('/projects/12/ai-settings', {
      method: 'PUT', body: JSON.stringify({ deadlineDigest: true }),
    })
  })

  it('không có quyền thì khoá công tắc', async () => {
    api.mockResolvedValueOnce(off)
    const w = await open('12', false)
    expect(w.findAll('button,input').every((b) => b.attributes('disabled') !== undefined)).toBe(true)
  })

  it('nhóm mẫu hoặc máy chủ chưa có phần này thì ẩn', async () => {
    expect((await open('nt106')).find('[data-test="ai-background"]').exists()).toBe(false)
    expect(api).not.toHaveBeenCalled()
    api.mockRejectedValueOnce(new Error('404'))
    expect((await open('12')).find('[data-test="ai-background"]').exists()).toBe(false)
  })
})
