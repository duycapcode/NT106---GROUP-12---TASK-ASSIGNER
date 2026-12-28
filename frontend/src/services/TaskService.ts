import { apiFetch } from '@/features/auth/services/api'
import type { Task, TaskActivityKind, TaskPriority, TaskStatus } from '@/features/workspace/types'
import type { ChannelMessageDto } from '@/services/ProjectService'
import { todayISO } from '@/features/workspace/utils/format'

interface TaskSubtaskDto {
  id: number
  title: string
  done: boolean
  assigneeId: string | null
}

interface TaskCommentDto {
  id: number
  authorId: string
  authorUsername: string
  at: string
  text: string
}

interface TaskActivityDto {
  id: number
  actorId: string
  actorUsername: string
  at: string
  kind: string
  value: string | null
}

interface TaskDto {
  taskId: number
  projectId: number
  title: string | null
  description: string | null
  status: TaskStatus | null
  priority?: TaskPriority | null
  assigneeId: string | null
  reviewerId?: string | null
  labels?: string[] | null
  startDate?: string | null
  dueDate: string | null
  dueTime?: string | null
  createdAt: string | null
  finishedAt: string | null
  order?: number
  version: number
  subtasks?: TaskSubtaskDto[]
  comments?: TaskCommentDto[]
  activity?: TaskActivityDto[]
}

export interface CreateProjectTask {
  title: string
  description: string
  status: TaskStatus
  priority?: TaskPriority
  assigneeId: string | null
  reviewerId?: string | null
  labels?: string[]
  startDate?: string | null
  dueDate: string | null
  dueTime?: string | null
  subtasks?: { title: string; done?: boolean; assigneeId?: string | null }[]
}

export interface UpdateProjectTask {
  version: number
  title?: string
  description?: string
  status?: TaskStatus
  priority?: TaskPriority
  hasStartDate?: boolean
  startDate?: string | null
  hasDueDate?: boolean
  dueDate?: string | null
  hasDueTime?: boolean
  dueTime?: string | null
  labels?: string[]
  hasAssigneeId?: boolean
  assigneeId?: string | null
  hasReviewerId?: boolean
  reviewerId?: string | null
  targetProjectId?: number | null
  beforeTaskId?: number | null
  moveToEnd?: boolean
}

export interface BulkTaskActionBody {
  action: 'status' | 'priority' | 'due' | 'assignee' | 'project' | 'delete'
  taskIds: number[]
  status?: TaskStatus
  priority?: TaskPriority
  dueDate?: string | null
  dueTime?: string | null
  assigneeId?: string | null
  hasAssigneeId?: boolean
  targetProjectId?: number | null
}

export interface BulkTaskResult {
  tasks: ServerTask[]
  deletedIds: number[]
}

export interface ShareTaskResult {
  channelId: number
  channelName: string
  message: ChannelMessageDto
}

export type ServerTask = Task & {
  version: number
  taskPeople?: { userId: string; username: string }[]
}

function fromApi(dto: TaskDto): ServerTask {
  const due = dto.dueDate ? new Date(dto.dueDate) : null
  const people = new Map<string, string>()
  for (const c of dto.comments ?? []) people.set(c.authorId, c.authorUsername)
  for (const a of dto.activity ?? []) people.set(a.actorId, a.actorUsername)

  return {
    id: String(dto.taskId),
    key: dto.taskId,
    projectId: String(dto.projectId),
    version: dto.version,
    title: dto.title ?? '',
    description: dto.description ?? '',
    status: dto.status ?? 'todo',
    priority: dto.priority ?? 'medium',
    assigneeId: dto.assigneeId,
    reviewerId: dto.reviewerId ?? null,
    labels: [...(dto.labels ?? [])],
    start: dto.startDate ? todayISO(new Date(dto.startDate)) : undefined,
    due: due ? todayISO(due) : '',
    time: dto.dueTime || undefined,
    createdAt: dto.createdAt ?? '',
    completedAt: dto.finishedAt,
    order: dto.order ?? dto.taskId,
    subtasks: (dto.subtasks ?? []).map((s) => ({
      id: String(s.id),
      title: s.title,
      done: s.done,
      assigneeId: s.assigneeId,
    })),
    comments: (dto.comments ?? []).map((c) => ({
      id: String(c.id),
      authorId: c.authorId,
      at: c.at,
      text: c.text,
    })),
    activity: (dto.activity ?? []).map((a) => ({
      id: String(a.id),
      actorId: a.actorId,
      at: a.at,
      kind: a.kind as TaskActivityKind,
      value: a.value,
    })),
    taskPeople: [...people.entries()].map(([userId, username]) => ({ userId, username })),
  }
}

const endpoint = (projectId: string | number) => `/projects/${projectId}/tasks`

export async function getProjectTasks(projectId: string, signal: AbortSignal): Promise<ServerTask[]> {
  const rows: TaskDto[] = await apiFetch(endpoint(projectId), { signal })
  return rows.map(fromApi)
}

export async function postProjectTask(
  projectId: string,
  body: CreateProjectTask,
  signal?: AbortSignal,
): Promise<ServerTask> {
  return fromApi(await apiFetch(endpoint(projectId), {
    method: 'POST',
    body: JSON.stringify(body),
    signal,
  }))
}

export async function putProjectTask(
  projectId: string,
  taskId: string,
  body: UpdateProjectTask,
  signal?: AbortSignal,
): Promise<ServerTask> {
  return fromApi(await apiFetch(`${endpoint(projectId)}/${taskId}`, {
    method: 'PUT',
    body: JSON.stringify(body),
    signal,
  }))
}

export async function patchTaskStatus(
  projectId: string,
  taskId: string,
  status: TaskStatus,
  version: number,
  signal?: AbortSignal,
): Promise<ServerTask> {
  return fromApi(await apiFetch(`${endpoint(projectId)}/${taskId}/status`, {
    method: 'PATCH',
    body: JSON.stringify({ status, version }),
    signal,
  }))
}

export async function postApproveTask(
  projectId: string,
  taskId: string,
  version: number,
  signal?: AbortSignal,
): Promise<ServerTask> {
  return fromApi(await apiFetch(`${endpoint(projectId)}/${taskId}/approve`, {
    method: 'POST',
    body: JSON.stringify({ version }),
    signal,
  }))
}

export async function postRequestChangesTask(
  projectId: string,
  taskId: string,
  version: number,
  signal?: AbortSignal,
): Promise<ServerTask> {
  return fromApi(await apiFetch(`${endpoint(projectId)}/${taskId}/request-changes`, {
    method: 'POST',
    body: JSON.stringify({ version }),
    signal,
  }))
}

export async function postDuplicateTask(
  projectId: string,
  taskId: string,
  signal?: AbortSignal,
): Promise<ServerTask> {
  return fromApi(await apiFetch(`${endpoint(projectId)}/${taskId}/duplicate`, {
    method: 'POST',
    signal,
  }))
}

export async function deleteProjectTask(
  projectId: string,
  taskId: string,
  signal?: AbortSignal,
): Promise<void> {
  await apiFetch(`${endpoint(projectId)}/${taskId}`, {
    method: 'DELETE',
    signal,
  })
}

export async function postBulkTasks(
  projectId: string,
  body: BulkTaskActionBody,
  signal?: AbortSignal,
): Promise<BulkTaskResult> {
  const res = await apiFetch(`${endpoint(projectId)}/bulk`, {
    method: 'POST',
    body: JSON.stringify(body),
    signal,
  }) as { tasks: TaskDto[]; deletedIds: number[] }
  return {
    tasks: (res.tasks ?? []).map(fromApi),
    deletedIds: res.deletedIds ?? [],
  }
}

export async function postTaskSubtask(
  projectId: string,
  taskId: string,
  title: string,
  signal?: AbortSignal,
): Promise<ServerTask> {
  return fromApi(await apiFetch(`${endpoint(projectId)}/${taskId}/subtasks`, {
    method: 'POST',
    body: JSON.stringify({ title }),
    signal,
  }))
}

export async function patchTaskSubtask(
  projectId: string,
  taskId: string,
  subtaskId: string,
  body: { done?: boolean; title?: string; assigneeId?: string | null; hasAssigneeId?: boolean },
  signal?: AbortSignal,
): Promise<ServerTask> {
  return fromApi(await apiFetch(`${endpoint(projectId)}/${taskId}/subtasks/${subtaskId}`, {
    method: 'PATCH',
    body: JSON.stringify(body),
    signal,
  }))
}

export async function deleteTaskSubtask(
  projectId: string,
  taskId: string,
  subtaskId: string,
  signal?: AbortSignal,
): Promise<ServerTask> {
  return fromApi(await apiFetch(`${endpoint(projectId)}/${taskId}/subtasks/${subtaskId}`, {
    method: 'DELETE',
    signal,
  }))
}

export async function postTaskComment(
  projectId: string,
  taskId: string,
  content: string,
  signal?: AbortSignal,
): Promise<ServerTask> {
  return fromApi(await apiFetch(`${endpoint(projectId)}/${taskId}/comments`, {
    method: 'POST',
    body: JSON.stringify({ content }),
    signal,
  }))
}

export async function postShareTask(
  projectId: string,
  taskId: string,
  body?: { channelId?: number; note?: string },
  signal?: AbortSignal,
): Promise<ShareTaskResult> {
  return apiFetch(`${endpoint(projectId)}/${taskId}/share`, {
    method: 'POST',
    body: JSON.stringify(body ?? {}),
    signal,
  }) as Promise<ShareTaskResult>
}
