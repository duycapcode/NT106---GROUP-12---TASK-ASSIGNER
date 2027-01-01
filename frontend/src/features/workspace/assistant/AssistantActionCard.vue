<script setup lang="ts">
import { computed, reactive, watch } from 'vue'
import { useTasks } from '../tasks/taskStore'
import { useGroups } from '../groups/useGroups'
import { APP_TITLES, appReady, isDestructive, isTaskCommand, type AnyCommand, type AppCommand, type AppLookup } from './appActions'
import AppActionFields from './AppActionFields.vue'
import { PRIORITY_TEXT, STATUS_TEXT } from './assistantActions'
import type { AssistantAction } from './useAssistant'
import type { TaskPriority, TaskStatus } from '../types'

/* =============================================================
 * Thẻ xác nhận lệnh của trợ lý (công việc, và các lệnh khác trong AppActionFields.vue). Chưa có gì thay đổi cho tới khi bấm Xác nhận;
 * các ô trên thẻ sửa được nếu trợ lý đọc sai ý. Xoá hiện màu đỏ kèm cảnh báo.
 * ============================================================= */

const props = defineProps<{
  action: AssistantAction
  people: { id: string; name: string }[]
}>()
const emit = defineEmits<{
  confirm: [command: AnyCommand]
  cancel: []
  edit: [command: AnyCommand]
  open: [to: { groupId: string; channelId?: string }]
}>()

const store = useTasks()
const editable = computed(() => props.action.state === 'pending' || props.action.state === 'error')

// Bản nháp để sửa trên thẻ (sao từ lệnh trợ lý đọc được)
const draft = reactive(JSON.parse(JSON.stringify(props.action.command)) as AnyCommand)

// Báo lại những gì sửa tay trên thẻ, để nhắn "tạo đi" cũng dùng đúng bản đã sửa
watch(draft, () => editable.value && emit('edit', JSON.parse(JSON.stringify(draft)) as AnyCommand))

const priorities = Object.entries(PRIORITY_TEXT) as [TaskPriority, string][]
const statuses = Object.entries(STATUS_TEXT) as [TaskStatus, string][]
const task = (id: string) => store.taskById(id)

const groups = useGroups()
const at: AppLookup = {
  task,
  groupName: (id) => (id ? groups.group(id)?.name : undefined),
  channelName: (g, id) => (g && id ? groups.group(g)?.channels.find((c) => c.id === id)?.name : undefined),
}
/** Chỉ người trong nhóm của việc đó mới nhận việc được. Người đang chọn mà không ở nhóm vẫn hiện, kèm ghi chú. */
function peopleIn(projectId: string | null | undefined, chosen: string | null | undefined) {
  const members = projectId ? groups.group(projectId)?.members : undefined
  if (!members?.length) return props.people
  const inside = new Set(members.map((m) => m.userId))
  return props.people.filter((p) => inside.has(p.id) || p.id === chosen).map((p) => (inside.has(p.id) ? p : { ...p, name: `${p.name} (không ở nhóm này)` }))
}
// Đổi nhóm mà người đang chọn không thuộc nhóm đó: chuyển về mình
watch(() => (draft.kind === 'create' ? draft.projectId : null), (id) => {
  const members = id ? groups.group(id)?.members : undefined
  if (draft.kind !== 'create' || !members?.length || !draft.assigneeId || members.some((m) => m.userId === draft.assigneeId)) return
  draft.assigneeId = members.some((m) => m.userId === store.meId.value) ? store.meId.value : null
})
const startLate = computed(() => {
  if (draft.kind === 'create') return !!draft.start && !!draft.due && draft.start > draft.due
  if (draft.kind !== 'update' || !draft.changes.start) return false
  const due = draft.changes.due ?? task(draft.taskId)?.due
  return !!due && draft.changes.start > due
})
const appDraft = computed(() => (isTaskCommand(draft) ? null : (draft as AppCommand)))
const danger = computed(() => isDestructive(draft))

const canConfirm = computed(() => {
  if (!editable.value || startLate.value) return false
  if (!isTaskCommand(draft)) return appReady(draft, at)
  if (draft.kind === 'create') return !!draft.title.trim() && !!draft.projectId
  if (draft.kind === 'update') return !!task(draft.taskId) && (draft.changes.title === undefined || !!draft.changes.title.trim())
  return draft.taskIds.some((id) => !!task(id))
})

function confirm() {
  if (!canConfirm.value) return
  const c = JSON.parse(JSON.stringify(draft)) as AnyCommand
  if (c.kind === 'create') {
    c.title = c.title.trim()
    if (c.subtasks) c.subtasks = c.subtasks.map((s) => s.trim()).filter(Boolean)
  }
  if (c.kind === 'delete') c.taskIds = c.taskIds.filter((id) => !!task(id))
  emit('confirm', c)
}

const title = computed(() =>
  !isTaskCommand(draft) ? APP_TITLES[draft.kind] : draft.kind === 'create' ? 'Tạo công việc' : draft.kind === 'update' ? 'Sửa công việc' : 'Xoá công việc',
)
</script>

<template>
  <div class="card" :class="[{ 'is-delete': danger }, `is-${action.state}`]" data-test="assistant-action">
    <p class="card__head">{{ title }}</p>

    <AppActionFields v-if="appDraft" :model-value="appDraft" :people="people" :editable="editable" :at="at" />

    <!-- Tạo việc: sửa được mọi ô -->
    <div v-else-if="draft.kind === 'create'" class="card__grid">
      <label>Tên việc
        <input v-model="draft.title" maxlength="200" :disabled="!editable" data-test="action-title" />
      </label>
      <label>Nhóm
        <select v-model="draft.projectId" :disabled="!editable" data-test="action-project">
          <option :value="null" disabled>Chọn nhóm…</option>
          <option v-for="p in store.projects" :key="p.id" :value="p.id">{{ p.name }}</option>
        </select>
      </label>
      <div class="card__row">
        <label>Ngày bắt đầu
          <input v-model="draft.start" type="date" :disabled="!editable" data-test="action-start" />
        </label>
        <label>Hạn chót
          <input v-model="draft.due" type="date" :disabled="!editable" data-test="action-due" />
        </label>
      </div>
      <div class="card__row">
        <label>Giao cho
          <select v-model="draft.assigneeId" :disabled="!editable" data-test="action-assignee">
            <option :value="null">Chưa giao ai</option>
            <option v-for="p in peopleIn(draft.projectId, draft.assigneeId)" :key="p.id" :value="p.id">{{ p.name }}</option>
          </select>
        </label>
        <label>Ưu tiên
          <select v-model="draft.priority" :disabled="!editable">
            <option v-for="[v, t] in priorities" :key="v" :value="v">{{ t }}</option>
          </select>
        </label>
      </div>
      <template v-if="draft.subtasks">
        <p class="card__sub">Việc con</p>
        <div v-for="(_, i) in draft.subtasks" :key="i" class="card__item">
          <input v-model="draft.subtasks[i]" maxlength="200" :aria-label="`Việc con ${i + 1}`" :disabled="!editable" data-test="action-subtask" />
          <button v-if="editable" type="button" class="card__x" :aria-label="`Bỏ việc con ${i + 1}`" @click="draft.subtasks.splice(i, 1)">×</button>
        </div>
      </template>
    </div>

    <!-- Sửa việc: chỉ những gì được yêu cầu đổi -->
    <div v-else-if="draft.kind === 'update'" class="card__grid">
      <p class="card__task">
        <template v-if="task(draft.taskId)">{{ task(draft.taskId)!.title }}</template>
        <template v-else>Công việc không còn nữa</template>
      </p>
      <label v-if="draft.changes.title !== undefined">Tên mới
        <input v-model="draft.changes.title" maxlength="200" :disabled="!editable" />
      </label>
      <label v-if="draft.changes.start !== undefined">Ngày bắt đầu
        <input v-model="draft.changes.start" type="date" :disabled="!editable" />
      </label>
      <label v-if="draft.changes.due !== undefined">Hạn mới
        <input v-model="draft.changes.due" type="date" :disabled="!editable" />
      </label>
      <label v-if="draft.changes.assigneeId !== undefined">Giao cho
        <select v-model="draft.changes.assigneeId" :disabled="!editable">
          <option :value="null">Chưa giao ai</option>
          <option v-for="p in peopleIn(task(draft.taskId)?.projectId, draft.changes.assigneeId)" :key="p.id" :value="p.id">{{ p.name }}</option>
        </select>
      </label>
      <label v-if="draft.changes.priority !== undefined">Ưu tiên
        <select v-model="draft.changes.priority" :disabled="!editable">
          <option v-for="[v, t] in priorities" :key="v" :value="v">{{ t }}</option>
        </select>
      </label>
      <label v-if="draft.changes.status !== undefined">Trạng thái
        <select v-model="draft.changes.status" :disabled="!editable">
          <option v-for="[v, t] in statuses" :key="v" :value="v">{{ t }}</option>
        </select>
      </label>
      <label v-if="draft.changes.reviewerId !== undefined">Người duyệt
        <select v-model="draft.changes.reviewerId" :disabled="!editable">
          <option :value="null">Không ai</option>
          <option v-for="p in peopleIn(task(draft.taskId)?.projectId, draft.changes.reviewerId)" :key="p.id" :value="p.id">{{ p.name }}</option>
        </select>
      </label>
      <label v-if="draft.changes.description !== undefined">Mô tả
        <textarea v-model="draft.changes.description" rows="3" maxlength="4000" :disabled="!editable" />
      </label>
    </div>

    <!-- Xoá việc -->
    <div v-else-if="draft.kind === 'delete'" class="card__grid">
      <ul class="card__list">
        <li v-for="id in draft.taskIds" :key="id">
          <template v-if="task(id)">{{ task(id)!.title }}</template>
          <template v-else>(đã xoá)</template>
        </li>
      </ul>
      <p v-if="editable" class="card__warn">Xoá rồi thì công việc, bình luận và việc con của nó mất luôn.</p>
    </div>

    <p v-if="editable && startLate" class="card__note" role="alert">Ngày bắt đầu phải trước hoặc trùng hạn chót.</p>
    <p v-if="action.note && action.state !== 'done'" class="card__note" role="alert">{{ action.note }}</p>

    <div v-if="editable || action.state === 'running'" class="card__actions">
      <button type="button" class="card__btn" :disabled="action.state === 'running'" data-test="action-cancel" @click="emit('cancel')">Huỷ</button>
      <button
        type="button"
        class="card__btn card__btn--go"
        :disabled="!canConfirm || action.state === 'running'"
        data-test="action-confirm"
        @click="confirm"
      >
        {{ action.state === 'running' ? 'Đang làm…' : danger ? 'Xoá' : 'Xác nhận' }}
      </button>
    </div>
    <div v-else class="card__end">
      <p class="card__state">{{ action.state === 'done' ? '✓ Đã làm' : 'Đã huỷ' }}</p>
      <button v-if="action.state === 'done' && action.open" type="button" class="card__btn" data-test="action-open" @click="emit('open', action.open)">
        {{ action.open.channelId ? 'Mở kênh' : 'Mở nhóm' }}
      </button>
    </div>
  </div>
</template>

<style scoped>
.card {
  margin-top: 8px;
  padding: 10px;
  border-radius: 10px;
  border: 1px solid var(--ws-border-strong, rgba(127, 127, 127, 0.25));
  background: var(--ws-surface, rgba(127, 127, 127, 0.06));
  display: grid;
  gap: 8px;
}
.card.is-delete {
  border-color: rgba(229, 72, 77, 0.55);
}
.card.is-done,
.card.is-cancelled {
  opacity: 0.75;
}
.card__head {
  margin: 0;
  font-size: 12px;
  font-weight: 700;
  text-transform: uppercase;
  letter-spacing: 0.03em;
  color: var(--ws-text-2, inherit);
}
.card.is-delete .card__head {
  color: #e5484d;
}
.card :deep(.card__grid),
.card__grid {
  display: grid;
  gap: 6px;
}
.card :deep(.card__row),
.card__row {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: 6px;
}
.card :deep(label) {
  display: grid;
  gap: 2px;
  font-size: 12px;
  color: var(--ws-text-2, inherit);
}
.card :deep(input),
.card :deep(select),
.card :deep(textarea) {
  font: inherit;
  font-size: 13px;
  padding: 5px 7px;
  border-radius: 6px;
  border: 1px solid var(--ws-border-strong, rgba(127, 127, 127, 0.3));
  background: var(--ws-surface-2, transparent);
  color: inherit;
  min-width: 0;
  text-overflow: ellipsis;
}
/* Danh sách xổ xuống do hệ điều hành vẽ: phải ghi rõ nền và chữ, kẻo chữ sáng nằm trên nền trắng */
.card :deep(option) {
  background: var(--ws-surface);
  color: var(--ws-text);
}
.card :deep(.card__task),
.card :deep(.card__list) {
  margin: 0;
  font-size: 13px;
  font-weight: 600;
}
.card :deep(.card__list) {
  padding-left: 18px;
}
.card :deep(.card__warn) {
  margin: 0;
  font-size: 12px;
  color: #e5484d;
}
.card__note {
  margin: 0;
  font-size: 12px;
  color: #e5484d;
}
.card__actions {
  display: flex;
  justify-content: flex-end;
  gap: 6px;
}
.card__btn {
  font: inherit;
  font-size: 13px;
  padding: 5px 12px;
  border-radius: 7px;
  border: 1px solid var(--ws-border-strong, rgba(127, 127, 127, 0.35));
  background: transparent;
  color: inherit;
  cursor: pointer;
}
.card__btn--go {
  border-color: transparent;
  background: var(--ws-accent, #7c6cff);
  color: #fff;
  font-weight: 600;
}
.card.is-delete .card__btn--go {
  background: #e5484d;
}
.card__btn:disabled {
  opacity: 0.55;
  cursor: default;
}
.card__state {
  margin: 0;
  font-size: 12px;
  color: var(--ws-text-2, inherit);
}
.card__sub {
  margin: 0;
  font-size: 12px;
  color: var(--ws-text-2, inherit);
}
.card :deep(textarea) {
  resize: vertical;
}
.card :deep(.card__item) {
  display: grid;
  grid-template-columns: 1fr auto;
  gap: 4px;
}
.card :deep(.card__x) {
  border: 0;
  background: transparent;
  color: inherit;
  cursor: pointer;
  font-size: 15px;
  line-height: 1;
  padding: 4px 6px;
}
.card :deep(.card__more) {
  justify-self: start;
  font: inherit;
  font-size: 12px;
  border: 0;
  background: transparent;
  color: var(--ws-accent, #7c6cff);
  cursor: pointer;
  padding: 2px 0;
}
.card :deep(.card__people) {
  display: flex;
  flex-wrap: wrap;
  gap: 4px;
  margin: 0;
  padding: 0;
  list-style: none;
  font-size: 13px;
}
.card :deep(.card__people li) {
  display: flex;
  align-items: center;
  padding: 2px 4px 2px 8px;
  border-radius: 999px;
  border: 1px solid var(--ws-border-strong, rgba(127, 127, 127, 0.3));
}
.card__end {
  display: flex;
  align-items: center;
  justify-content: space-between;
}
</style>
