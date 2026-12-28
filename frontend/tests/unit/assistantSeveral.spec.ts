import { describe, expect, it } from 'vitest'
import { hasSeveral, type CommandContext } from '@/features/workspace/assistant/assistantActions'

const t = (key: number, title: string) => ({ id: String(key), key, title, due: '', projectId: '1', status: 'todo', priority: 'medium' }) as any
const ctx: CommandContext = { tasks: [t(9, 'Kiểm thử app'), t(12, 'Viết báo cáo và sửa lỗi')], projects: [], me: 'me', people: [], today: '2026-12-25' }

describe('hasSeveral: câu nhờ nhiều việc', () => {
  it.each(['tạo việc mua nước và việc in poster, hạn mai', 'tạo việc mua nước, tạo việc in poster', 'đánh dấu xong TF-9 rồi giao TF-12 cho An',
    'tạo việc mua nước rồi giao TF-9 cho An', 'giao TF-9 và TF-12 cho An'])('nhiều: %s', (q) => expect(hasSeveral(q, ctx)).toBe(true))
  it.each(['tạo việc mua bánh và nước, hạn mai', 'dời TF-9 sang thứ 6 rồi giao cho An', 'tạo việc họp nhóm, việc này gấp', 'xoá TF-9 và TF-12',
    'đổi hạn Viết báo cáo và sửa lỗi sang thứ 6', 'tạo việc "dọn dẹp và việc nhà"', 'có nên tạo việc A và việc B?'])('một: %s', (q) => expect(hasSeveral(q, ctx)).toBe(false))
})
