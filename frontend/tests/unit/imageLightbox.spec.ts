import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import ImageLightbox from '@/features/workspace/groups/components/ImageLightbox.vue'
import MessageItem from '@/features/workspace/groups/components/MessageItem.vue'
import type { Message } from '@/features/workspace/groups/types'

const { downloadAttachment } = vi.hoisted(() => ({ downloadAttachment: vi.fn(async () => ({ ok: true, value: undefined })) }))

// MessageItem chỉ cần vài hàm của store; các hàm khác trả giá trị rỗng
vi.mock('@/features/workspace/groups/useGroups', async () => {
  const { ref } = await import('vue')
  const known: Record<string, unknown> = {
    meId: ref('u-me'),
    person: () => ({ id: 'u-a', name: 'An', username: 'an', color: '#888', status: 'online' }),
    displayName: () => 'An',
    nameColor: () => '#888',
    splitMentions: (_g: string, text: string) => [{ text, mention: false, me: false }],
    threadReplies: () => [],
    canPost: () => ({ ok: true, value: null }),
    downloadAttachment,
  }
  const store = new Proxy(known, { get: (t, k: string) => (k in t ? t[k] : () => null) })
  return { useGroups: () => store }
})

beforeAll(() => {
  URL.createObjectURL = vi.fn(() => 'blob:anh')
  URL.revokeObjectURL = vi.fn()
})
afterEach(() => {
  document.body.innerHTML = ''
  downloadAttachment.mockClear()
})

const imageMessage = (): Message => ({
  id: '1', channelId: 'c1', authorId: 'u-a', at: new Date().toISOString(), text: '',
  reactions: [], pinned: false,
  attachments: [{ id: 'a1', name: 'anh.png', size: 2048, kind: 'image', file: new File(['x'], 'anh.png', { type: 'image/png' }) }],
} as unknown as Message)

describe('Ảnh đính kèm trong tin nhắn', () => {
  it('bấm vào ảnh thì mở xem cỡ lớn, không tải xuống', async () => {
    const w = mount(MessageItem, { props: { message: imageMessage(), groupId: 'g1' }, attachTo: document.body, global: { stubs: { RouterLink: true } } })
    await flushPromises()
    await w.get('[data-test="image-open"]').trigger('click')
    expect(document.querySelector('[data-test="image-lightbox"]')).not.toBeNull()
    expect(downloadAttachment).not.toHaveBeenCalled()
    w.unmount()
  })

  it('nút tải ở ảnh và nút Tải xuống trong khung xem đều tải tệp', async () => {
    const w = mount(MessageItem, { props: { message: imageMessage(), groupId: 'g1' }, attachTo: document.body, global: { stubs: { RouterLink: true } } })
    await flushPromises()
    await w.get('[data-test="image-download"]').trigger('click')
    expect(downloadAttachment).toHaveBeenCalledTimes(1)
    await w.get('[data-test="image-open"]').trigger('click')
    ;(document.querySelector('[data-test="lightbox-download"]') as HTMLButtonElement).click()
    expect(downloadAttachment).toHaveBeenCalledTimes(2)
    w.unmount()
  })
})

describe('Khung xem ảnh', () => {
  it('bấm ảnh để phóng to / thu về, Esc để đóng', async () => {
    const w = mount(ImageLightbox, { props: { src: 'blob:anh', name: 'anh.png' }, attachTo: document.body })
    const img = document.querySelector('[data-test="lightbox-image"]') as HTMLImageElement
    img.click()
    await flushPromises()
    expect(img.classList.contains('is-zoomed')).toBe(true)
    img.click()
    await flushPromises()
    expect(img.classList.contains('is-zoomed')).toBe(false)
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }))
    expect(w.emitted('close')).toHaveLength(1)
    w.unmount()
  })
})
