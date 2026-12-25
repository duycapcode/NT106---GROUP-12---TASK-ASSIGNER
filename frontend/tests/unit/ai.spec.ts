import { beforeEach, describe, expect, it, vi } from 'vitest'
import { __resetGroups } from '@/features/workspace/groups/useGroups'
import { analyzeTask, analyzing, describeAiError, openTasksOf } from '@/features/workspace/tasks/aiService'
import { __resetTasks, useTasks } from '@/features/workspace/tasks/taskStore'
import type { TaskAi } from '@/features/workspace/types'

const apiFetch = vi.hoisted(() => vi.fn())
vi.mock('@/features/auth/services/api', () => ({ apiFetch }))

let s: ReturnType<typeof useTasks>

const AI: TaskAi = {
  estimatedHours: 4,
  feasibility: 'medium',
  reason: 'Còn 2 ngày.',
  steps: ['Cài thư viện', 'Làm form'],
  model: 'gemini-helium',
  at: '2026-12-16T03:00:00.000Z',
}

beforeEach(() => {
  apiFetch.mockReset()
  analyzing.clear()
  __resetGroups({ aiDelay: 0 })
  __resetTasks()
  s = useTasks()
})

describe('AI phân tích: gọi API', () => {
  it('gửi tên, mô tả, hạn chót, hôm nay và số việc đang mở; trả về kết quả kèm thời điểm', async () => {
    apiFetch.mockResolvedValue({ estimatedHours: 3.5, feasibility: 'high', reason: 'ok', steps: ['a', 'b', 'c'], model: 'gemini-helium' })
    const task = s.tasks.value[0]

    const result = await analyzeTask(task, 6)

    expect(apiFetch).toHaveBeenCalledTimes(1)
    const [endpoint, options] = apiFetch.mock.calls[0]
    expect(endpoint).toBe('/ai/analyze')
    expect(options.method).toBe('POST')
    const body = JSON.parse(options.body)
    expect(body).toMatchObject({ title: task.title, dueDate: task.due, openTasks: 6 })
    expect(body.today).toMatch(/^\d{4}-\d{2}-\d{2}$/)

    expect(result).toMatchObject({ estimatedHours: 3.5, feasibility: 'high', steps: ['a', 'b', 'c'], model: 'gemini-helium' })
    expect(Number.isNaN(Date.parse(result.at))).toBe(false)
  })

  it('mô tả rỗng được gửi là null', async () => {
    apiFetch.mockResolvedValue({ estimatedHours: 1, feasibility: 'low', reason: 'x', steps: ['a'], model: 'm' })
    const task = { ...s.tasks.value[0], description: '' }
    await analyzeTask(task, 0)
    expect(JSON.parse(apiFetch.mock.calls[0][1].body).description).toBeNull()
  })
})

describe('AI phân tích: số việc đang mở của người được giao', () => {
  it('chỉ đếm việc chưa xong của cùng người, không tính chính nó', () => {
    const t = s.tasks.value.find((x) => x.assigneeId)!
    const expected = s.tasks.value.filter((x) => x.id !== t.id && x.assigneeId === t.assigneeId && x.status !== 'done').length
    expect(openTasksOf(t, s.tasks.value)).toBe(expected)
  })

  it('chưa giao cho ai thì là 0', () => {
    const t = { ...s.tasks.value[0], assigneeId: null }
    expect(openTasksOf(t, s.tasks.value)).toBe(0)
  })
})

describe('AI phân tích: lưu kết quả vào việc', () => {
  it('lưu, đọc lại và xoá được', () => {
    const t = s.tasks.value[0]
    expect(t.ai ?? null).toBeNull()

    expect(s.setAiAnalysis(t.id, AI).ok).toBe(true)
    expect(s.taskById(t.id)?.ai).toEqual(AI)

    s.setAiAnalysis(t.id, null)
    expect(s.taskById(t.id)?.ai).toBeNull()
  })

  it('việc không tồn tại thì báo lỗi', () => {
    const r = s.setAiAnalysis('khong-co', AI)
    expect(r.ok).toBe(false)
  })

  it('bước gợi ý thêm được làm việc con', () => {
    const t = s.tasks.value[0]
    const before = t.subtasks.length
    for (const step of AI.steps) s.addSubtask(t.id, step)
    expect(s.taskById(t.id)?.subtasks.map((x) => x.title)).toEqual(expect.arrayContaining(AI.steps))
    expect(s.taskById(t.id)?.subtasks.length).toBe(before + AI.steps.length)
  })
})

describe('AI phân tích: thông báo lỗi dễ hiểu', () => {
  it.each([
    [new Error('User chưa đăng nhập'), /đăng nhập bằng tài khoản thật/],
    [new TypeError('Failed to fetch'), /backend đã chạy chưa/],
    [new Error('API Error: 401 Unauthorized'), /hết hạn/],
    [new Error('API Error: 400 Bad Request'), /chưa đủ thông tin/],
    [new Error('API Error: 409 Conflict'), /đang phân tích một việc khác/],
    [new Error('API Error: 502 Bad Gateway'), /sai định dạng/],
    [new Error('API Error: 503 Service Unavailable'), /API key/],
    [new Error('API Error: 500 Internal Server Error'), /thử lại sau/],
  ])('%s', (error, expected) => {
    expect(describeAiError(error)).toMatch(expected)
  })
})
