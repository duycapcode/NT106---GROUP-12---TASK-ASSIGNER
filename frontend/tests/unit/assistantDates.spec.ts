import { describe, expect, it } from 'vitest'
import { findDue, fold, parseCommand, type CommandContext } from '@/features/workspace/assistant/assistantActions'

const today = '2026-12-25'
const ctx: CommandContext = {
  tasks: [{ id: '9', key: 9, title: 'Viết báo cáo', due: '2026-12-28', projectId: '1', status: 'todo', priority: 'medium' } as any],
  projects: [], me: 'me', people: [], today,
}
describe('ngày tương đối', () => {
  it.each([['đầu tháng sau', '2027-01-01'], ['cuối tháng', '2026-12-31'], ['cuối tháng này', '2026-12-31'], ['cuối tháng sau', '2027-01-31'],
    ['giữa tháng sau', '2027-01-15'], ['đầu tuần sau', '2026-12-28'], ['2 tuần nữa', '2027-01-08'], ['cuối tuần', '2026-12-27'], ['tuần sau', '2027-01-01']])(
    '%s', (q, want) => expect(findDue(fold(`hạn ${q}`), today)?.value).toBe(want))
  it.each([['lùi hạn TF-9 thêm 3 ngày', '2026-12-31'], ['gia hạn TF-9 3 ngày', '2026-12-31'], ['lùi hạn Viết báo cáo thêm 1 tuần', '2027-01-04'],
    ['dời hạn TF-9 sớm hơn 2 ngày', '2026-12-26'], ['đổi hạn TF-9 sang 3 ngày nữa', '2026-12-28'], ['dời TF-9 sang đầu tháng sau', '2027-01-01']])(
    '%s', (q, want) => {
      const r = parseCommand(q, ctx)
      // Câu "dời …" code có thể để AI đọc; đã đọc thì phải đúng ngày
      if (r === null) expect(q).toMatch(/^dời/)
      else expect(r).toMatchObject({ ok: true, command: { changes: { due: want } } })
    })
})
