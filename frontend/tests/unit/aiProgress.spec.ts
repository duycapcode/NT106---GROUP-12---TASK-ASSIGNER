import { describe, expect, it } from 'vitest'
import { draftText, isAiStage, progressLabel } from '@/features/workspace/assistant/aiProgress'

describe('tiến độ AI khi đang trả lời', () => {
  it('mỗi bước có câu báo, không hiện suy nghĩ của model', () => {
    expect(progressLabel('reading')).toMatch(/đọc/)
    expect(progressLabel('writing')).toMatch(/viết/)
    expect(progressLabel('checking')).toMatch(/soát/)
    expect(progressLabel('retrying')).toMatch(/viết lại/)
  })
  it('chỉ nhận bước hợp lệ từ máy chủ', () => {
    expect(isAiStage('writing')).toBe(true)
    expect(isAiStage('thinking')).toBe(false)
    expect(isAiStage(3)).toBe(false)
  })
  it('bản nháp bỏ "HỎI LẠI:" và dấu đậm', () => {
    expect(draftText('HỎI LẠI: Bạn hỏi **TF-9** hay TF-11?')).toBe('Bạn hỏi TF-9 hay TF-11?')
    expect(draftText('  Ưu tiên **TF-157**')).toBe('Ưu tiên TF-157')
  })
})
