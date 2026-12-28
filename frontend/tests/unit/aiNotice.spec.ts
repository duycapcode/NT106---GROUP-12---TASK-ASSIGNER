import { mount } from '@vue/test-utils'
import { describe, expect, it, vi } from 'vitest'
const s = vi.hoisted(() => ({ ai: true }))
vi.mock('@/features/workspace/groups/useGroups', () => ({
  useGroups: () => ({ meId: { value: 'me' }, canPost: () => ({ ok: true }), canUseAI: () => s.ai, can: () => true, group: () => null, typing: { value: {} },
    displayName: () => 'x', person: () => ({ name: 'x', username: 'x' }), notifyTyping: () => {} }),
}))
import MessageComposer from '@/features/workspace/groups/components/MessageComposer.vue'
const make = () => mount(MessageComposer, { props: { groupId: 'g', channel: { id: 'c', name: 'chung', aiAccess: true } as any } })
describe('nhắc khi hỏi AI trong kênh', () => {
  it('chỉ hiện khi tin có gọi AI', async () => {
    const w = make(); const box = w.get('[data-test=composer-input]')
    await box.setValue('chào cả nhà'); expect(w.find('[data-test=ai-notice]').exists()).toBe(false)
    await box.setValue('@ai taskflow tóm tắt'); expect(w.get('[data-test=ai-notice]').text()).toContain('Google')
  })
  it('kênh tắt AI thì không hiện', async () => {
    s.ai = false; const w = make()
    await w.get('[data-test=composer-input]').setValue('@AI TaskFlow tóm tắt'); expect(w.find('[data-test=ai-notice]').exists()).toBe(false)
  })
})
