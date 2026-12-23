<script setup lang="ts">
import { computed, reactive, watch } from 'vue'
import { useTasks } from '../tasks/taskStore'
import { PRIORITY_TEXT, STATUS_TEXT, type TaskCommand } from './assistantActions'
import type { AssistantAction } from './useAssistant'
import type { TaskPriority, TaskStatus } from '../types'

/* =============================================================
 * Thẻ xác nhận lệnh tạo / sửa / xoá việc của trợ lý. Chưa có gì thay đổi cho tới khi bấm Xác nhận;
 * các ô trên thẻ sửa được nếu trợ lý đọc sai ý. Xoá hiện màu đỏ kèm cảnh báo.
 * ============================================================= */

const props = defineProps<{
  action: AssistantAction
  people: { id: string; name: string }[]
}>()
const emit = defineEmits<{ confirm: [command: TaskCommand]; cancel: []; edit: [command: TaskCommand] }>()

const store = useTasks()
const editable = computed(() => props.action.state === 'pending' || props.action.state === 'error')

// Bản nháp để sửa trên thẻ (sao từ lệnh trợ lý đọc được)
const draft = reactive(JSON.parse(JSON.stringify(props.action.command)) as TaskCommand)

// Báo lại những gì sửa tay trên thẻ, để nhắn "tạo đi" cũng dùng đúng bản đã sửa
watch(draft, () => editable.value && emit('edit', JSON.parse(JSON.stringify(draft)) as TaskCommand))

const priorities = Object.entries(PRIORITY_TEXT) as [TaskPriority, string][]
const statuses = Object.entries(STATUS_TEXT) as [TaskStatus, string][]
const task = (id: string) => store.taskById(id)

const canConfirm = computed(() => {
  if (!editable.value) return false
  if (draft.kind === 'create') return !!draft.title.trim() && !!draft.projectId
  if (draft.kind === 'update') return !!task(draft.taskId) && (draft.changes.title === undefined || !!draft.changes.title.trim())
  return draft.taskIds.some((id) => !!task(id))
})

function confirm() {
  if (!canConfirm.value) return
  const c = JSON.parse(JSON.stringify(draft)) as TaskCommand
  if (c.kind === 'create') c.title = c.title.trim()
  if (c.kind === 'delete') c.taskIds = c.taskIds.filter((id) => !!task(id))
  emit('confirm', c)
}

const title = computed(() =>
  draft.kind === 'create' ? 'Tạo công việc' : draft.kind === 'update' ? 'Sửa công việc' : 'Xoá công việc',
)
</script>

<template>
  <div class="card" :class="[`is-${draft.kind}`, `is-${action.state}`]" data-test="assistant-action">
    <p class="card__head">{{ title }}</p>

    <!-- Tạo việc: sửa được mọi ô -->
    <div v-if="draft.kind === 'create'" class="card__grid">
      <label>Tên việc
        <input v-model="draft.title" maxlength="200" :disabled="!editable" data-test="action-title" />
      </label>
      <label>Nhóm
        <select v-model="draft.projectId" :disabled="!editable" data-test="action-project">
          <option :value="null" disabled>Chọn nhóm…</option>
          <option v-for="p in store.projects" :key="p.id" :value="p.id">{{ p.name }}</option>
        </select>
      </label>
      <label v-if="draft.start !== undefined">Bắt đầu (ghi vào mô tả)
        <input v-model="draft.start" type="date" :disabled="!editable" data-test="action-start" />
      </label>
      <div class="card__row">
        <label>Hạn chót
          <input v-model="draft.due" type="date" :disabled="!editable" data-test="action-due" />
        </label>
        <label>Ưu tiên
          <select v-model="draft.priority" :disabled="!editable">
            <option v-for="[v, t] in priorities" :key="v" :value="v">{{ t }}</option>
          </select>
        </label>
      </div>
      <label>Giao cho
        <select v-model="draft.assigneeId" :disabled="!editable" data-test="action-assignee">
          <option :value="null">Chưa giao ai</option>
          <option v-for="p in people" :key="p.id" :value="p.id">{{ p.name }}</option>
        </select>
      </label>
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
      <label v-if="draft.changes.start !== undefined">Bắt đầu (ghi vào mô tả)
        <input v-model="draft.changes.start" type="date" :disabled="!editable" />
      </label>
      <label v-if="draft.changes.due !== undefined">Hạn mới
        <input v-model="draft.changes.due" type="date" :disabled="!editable" />
      </label>
      <label v-if="draft.changes.assigneeId !== undefined">Giao cho
        <select v-model="draft.changes.assigneeId" :disabled="!editable">
          <option :value="null">Chưa giao ai</option>
          <option v-for="p in people" :key="p.id" :value="p.id">{{ p.name }}</option>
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
    </div>

    <!-- Xoá việc -->
    <div v-else class="card__grid">
      <ul class="card__list">
        <li v-for="id in draft.taskIds" :key="id">
          <template v-if="task(id)">{{ task(id)!.title }}</template>
          <template v-else>(đã xoá)</template>
        </li>
      </ul>
      <p v-if="editable" class="card__warn">Xoá rồi thì công việc, bình luận và việc con của nó mất luôn.</p>
    </div>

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
        {{ action.state === 'running' ? 'Đang làm…' : draft.kind === 'delete' ? 'Xoá' : 'Xác nhận' }}
      </button>
    </div>
    <p v-else class="card__state">{{ action.state === 'done' ? '✓ Đã làm' : 'Đã huỷ' }}</p>
  </div>
</template>

<style scoped>
.card {
  margin-top: 8px;
  padding: 10px;
  border-radius: 10px;
  border: 1px solid var(--border, rgba(127, 127, 127, 0.25));
  background: var(--surface, rgba(127, 127, 127, 0.06));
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
  color: var(--text-2, inherit);
}
.card.is-delete .card__head {
  color: #e5484d;
}
.card__grid {
  display: grid;
  gap: 6px;
}
.card__row {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: 6px;
}
.card label {
  display: grid;
  gap: 2px;
  font-size: 12px;
  color: var(--text-2, inherit);
}
.card input,
.card select {
  font: inherit;
  font-size: 13px;
  padding: 5px 7px;
  border-radius: 6px;
  border: 1px solid var(--border, rgba(127, 127, 127, 0.3));
  background: var(--bg, transparent);
  color: inherit;
  min-width: 0;
}
.card__task,
.card__list {
  margin: 0;
  font-size: 13px;
  font-weight: 600;
}
.card__list {
  padding-left: 18px;
}
.card__warn {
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
  border: 1px solid var(--border, rgba(127, 127, 127, 0.35));
  background: transparent;
  color: inherit;
  cursor: pointer;
}
.card__btn--go {
  border-color: transparent;
  background: var(--accent, #7c6cff);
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
  color: var(--text-2, inherit);
}
</style>
