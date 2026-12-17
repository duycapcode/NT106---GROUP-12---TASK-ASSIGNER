import { beforeEach, describe, expect, it, vi } from 'vitest'
import type { StreamChatInput } from '@/features/workspace/assistant/assistantService'

const ai = vi.hoisted(() => ({ answers: [] as string[], calls: [] as StreamChatInput[] }))
vi.mock('@/features/workspace/assistant/assistantService', async (orig) => ({
  ...(await orig<typeof import('@/features/workspace/assistant/assistantService')>()),
  streamChat: async (input: StreamChatInput) => {
    ai.calls.push(input)
    input.onChunk(ai.answers.shift() ?? '')
  },
}))

import { __resetAssistant, useAssistant } from '@/features/workspace/assistant/useAssistant'
import { useTasks } from '@/features/workspace/tasks/taskStore'

describe('Trợ lý: soát câu trả lời của AI', () => {
  beforeEach(() => {
    __resetAssistant()
    ai.answers = []
    ai.calls = []
  })

  it('câu trả lời có mã việc bịa: hỏi lại một lần kèm chỉ chỗ sai, dùng câu trả lời mới', async () => {
    const real = useTasks().tasks.value[0]
    ai.answers = ['Bạn nên làm TF-999 trước.', `Bạn nên làm TF-${real.key} trước.`]
    const a = useAssistant()
    await a.askAi('Gợi ý cách sắp xếp việc tuần này')
    expect(ai.calls).toHaveLength(2)
    const retry = ai.calls[1].messages
    expect(retry.at(-2)).toEqual({ role: 'assistant', content: 'Bạn nên làm TF-999 trước.' })
    expect(retry.at(-1)?.content).toContain('TF-999 không có trong dữ liệu công việc')
    expect(a.messages.value.at(-1)?.text).toBe(`Bạn nên làm TF-${real.key} trước.`)
  })

  it('vẫn sai sau khi hỏi lại thì không hiện câu bịa', async () => {
    ai.answers = ['Làm TF-999 trước.', 'Làm TF-998 trước.']
    const a = useAssistant()
    await a.askAi('Gợi ý cách sắp xếp việc tuần này')
    const last = a.messages.value.at(-1)!.text
    expect(last).toContain('Mình chưa trả lời chắc chắn')
    expect(last).not.toContain('Làm TF-998')
  })

  it('câu trả lời khớp dữ liệu thì chỉ gọi AI một lần', async () => {
    ai.answers = ['Hãy chia việc lớn thành các bước nhỏ.']
    const a = useAssistant()
    await a.askAi('Gợi ý cách sắp xếp việc tuần này')
    expect(ai.calls).toHaveLength(1)
  })
})
