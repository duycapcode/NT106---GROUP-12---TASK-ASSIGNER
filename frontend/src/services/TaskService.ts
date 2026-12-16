import { apiFetch } from '@/features/auth/services/api'
import type { Task, TaskStatus } from '@/features/workspace/types'
import { todayISO } from '@/features/workspace/utils/format'

interface TaskDto {
  taskId: number
  projectId: number
  title: string | null
  description: string | null
  status: TaskStatus | null
  assigneeId: string | null
  dueDate: string | null
  createdAt: string | null
  finishedAt: string | null
  version: number
}

export interface CreateProjectTask {
  title: string
  description: string
  status: TaskStatus
  assigneeId: string | null
  dueDate: string | null
}

export type ServerTask = Task & { version: number }

function fromApi(dto: TaskDto): ServerTask {
  const due = dto.dueDate ? new Date(dto.dueDate) : null
  return {
    id: String(dto.taskId),
    key: dto.taskId,
    projectId: String(dto.projectId),
    version: dto.version,
    title: dto.title ?? '',
    description: dto.description ?? '',
    status: dto.status ?? 'todo',
    assigneeId: dto.assigneeId,
    due: due ? todayISO(due) : '',
    time: due ? due.toTimeString().slice(0, 5) : undefined,
    createdAt: dto.createdAt ?? '',
    completedAt: dto.finishedAt,
    order: dto.taskId,
    // Các trường giao diện cũ chưa có trong API bước 5.
    priority: 'medium',
    reviewerId: null,
    labels: [],
    subtasks: [],
    comments: [],
    activity: [],
  }
}

const endpoint = (projectId: string) => `/projects/${projectId}/tasks`

export async function getProjectTasks(projectId: string, signal: AbortSignal): Promise<ServerTask[]> {
  const rows: TaskDto[] = await apiFetch(endpoint(projectId), { signal })
  return rows.map(fromApi)
}

export async function postProjectTask(projectId: string, body: CreateProjectTask, signal: AbortSignal): Promise<ServerTask> {
  return fromApi(await apiFetch(endpoint(projectId), {
    method: 'POST', body: JSON.stringify(body), signal,
  }))
}

export async function patchTaskStatus(
  projectId: string, taskId: string, status: TaskStatus, version: number, signal: AbortSignal,
): Promise<ServerTask> {
  return fromApi(await apiFetch(`${endpoint(projectId)}/${taskId}/status`, {
    method: 'PATCH', body: JSON.stringify({ status, version }), signal,
  }))
}
