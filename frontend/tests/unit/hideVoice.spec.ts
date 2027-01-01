import { afterEach, describe, expect, it } from 'vitest'
import { FEATURES, isHiddenChannel, shownCategories } from '@/features/workspace/groups/features'
import type { Channel, Group } from '@/features/workspace/groups/types'

const ch = (id: string, type: Channel['type'], categoryId: string) => ({ id, type, categoryId }) as Channel
const group = {
  categories: [{ id: 'a', name: 'Kênh văn bản' }, { id: 'b', name: 'Kênh thoại' }, { id: 'c', name: 'Trống' }, { id: 'd', name: 'Lẫn' }],
  channels: [ch('1', 'text', 'a'), ch('2', 'voice', 'b'), ch('3', 'voice', 'd'), ch('4', 'announcement', 'd')],
} as Group

afterEach(() => { FEATURES.voice = false })

describe('Ẩn kênh thoại', () => {
  it('ẩn kênh thoại và danh mục chỉ có kênh thoại, giữ danh mục trống', () => {
    expect(group.channels.filter((c) => !isHiddenChannel(c)).map((c) => c.id)).toEqual(['1', '4'])
    expect(shownCategories(group).map((c) => c.id)).toEqual(['a', 'c', 'd'])
  })
  it('bật lại tính năng thì hiện đủ', () => {
    FEATURES.voice = true
    expect(shownCategories(group)).toHaveLength(4)
    expect(group.channels.some(isHiddenChannel)).toBe(false)
  })
})
