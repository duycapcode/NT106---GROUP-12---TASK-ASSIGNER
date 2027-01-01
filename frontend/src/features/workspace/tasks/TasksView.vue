<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { taskLabel } from './taskNames'
import { useRoute, useRouter, type LocationQuery } from 'vue-router'
import AppIcon from '@/shared/components/AppIcon.vue'
import BaseButton from '@/shared/components/BaseButton.vue'
import ConfirmModal from '../components/ConfirmModal.vue'
import CreateTaskModal from '../components/CreateTaskModal.vue'
import { useToast } from '../composables/useToast'
import { useGroups } from '../groups/useGroups'
import type { Task } from '../types'
import BulkBar from './components/BulkBar.vue'
import TaskBoard from './components/TaskBoard.vue'
import TaskDrawer from './components/TaskDrawer.vue'
import TaskList from './components/TaskList.vue'
import TaskToolbar from './components/TaskToolbar.vue'
import { ensureProject, taskCode, useTasks } from './taskStore'
import { useTaskActions } from './useTaskActions'
import { type CreateDefaults, useTaskView } from './useTaskView'
import './tasks.css'

const route = useRoute()
const router = useRouter()
const store = useTasks()
const view = useTaskView()
const groups = useGroups()
const actions = useTaskActions()
const toast = useToast()

const { remoteTasks, tasksLoading, taskNotice } = store
if (!remoteTasks.value) {
  for (const g of groups.groups.value) ensureProject(g)
}
const hasProjects = computed(() => !tasksLoading.value && store.projects.length > 0)
const canCreate = computed(() =>
  hasProjects.value && (!remoteTasks.value || store.projects.some((p) => groups.can(p.id, 'EDIT_TASKS') || groups.can(p.id, 'ASSIGN_TASKS'))),
)

const subtitle = computed(() =>
  view.prefs.view === 'board'
    ? 'Kéo thẻ sang cột khác để đổi trạng thái. Gom theo nhóm để xem việc của từng đội.'
    : 'Chọn nhiều việc để đổi trạng thái, giao việc hoặc đặt hạn chót cùng lúc.',
)

/* ---------------- Đồng bộ với URL: ?task=TF-128 · ?view=list · ?scope=launch ---------------- */

function setQuery(patch: Record<string, string | undefined>): void {
  const query: LocationQuery = { ...route.query }
  for (const [k, v] of Object.entries(patch)) {
    if (v === undefined) delete query[k]
    else query[k] = v
  }
  router.replace({ query })
}

const activeTask = computed(() => {
  const code = route.query.task
  return typeof code === 'string' ? store.taskByCode(code) : undefined
})

watch(
  [() => route.query.task, tasksLoading, taskNotice],
  ([code, loading, notice]) => {
    if (loading || notice) return
    if (typeof code === 'string' && !store.taskByCode(code)) {
      toast.show(`Không tìm thấy công việc ${code}.`, 'error')
      setQuery({ task: undefined })
    }
  },
  { immediate: true },
)

watch(
  () => route.query.view,
  (v) => {
    if (v === 'list' || v === 'board') view.prefs.view = v
  },
  { immediate: true },
)
watch(
  () => view.prefs.view,
  (v) => {
    if ((route.query.view ?? 'board') !== v) setQuery({ view: v === 'board' ? undefined : v })
    if (v === 'board') selected.value = []
  },
)

watch(
  [() => route.query.scope, tasksLoading],
  ([s, loading]) => {
    if (loading) return
    const id = typeof s === 'string' && store.projects.some((p) => p.id === s) ? s : null
    if (view.filters.projectId !== id) view.filters.projectId = id
  },
  { immediate: true },
)
watch(
  () => view.filters.projectId,
  (id) => {
    if ((route.query.scope ?? null) !== id) setQuery({ scope: id ?? undefined })
  },
)

/* Liên kết từ Tổng quan / Thống kê: ?reset=1 · ?status=review · ?mine=1 (áp dụng một lần rồi gỡ khỏi URL) */
watch(
  () => [route.query.reset, route.query.status, route.query.mine] as const,
  ([reset, status, mine]) => {
    if (reset === undefined && status === undefined && mine === undefined) return
    if (reset === '1') {
      view.clearFilters()
      view.prefs.groupBy = 'project'
    }
    if (typeof status === 'string' && (view.STATUS_ORDER as string[]).includes(status)) {
      view.filters.status = status as Task['status']
      // Lọc một trạng thái thì danh sách dễ đọc hơn bảng 4 cột
      view.prefs.view = 'list'
    }
    if (mine !== undefined) view.filters.mine = mine === '1'
    setQuery({ reset: undefined, status: undefined, mine: undefined })
  },
  { immediate: true },
)

function openTask(task: Task): void {
  setQuery({ task: taskCode(task) })
}

function closeTask(): void {
  setQuery({ task: undefined })
}

/* ---------------- Tạo ---------------- */

const creating = ref(false)
const createDefaults = ref<CreateDefaults | undefined>(undefined)

function openCreate(defaults?: CreateDefaults): void {
  if (!canCreate.value) return
  createDefaults.value = defaults ?? { projectId: view.filters.projectId ?? undefined }
  creating.value = true
}

function onCreated(task: Task): void {
  toast.show(`Đã tạo ${taskLabel(task)}.`, 'success', { label: 'Mở', run: () => openTask(task) })
}

/* ---------------- Chọn nhiều & xoá ---------------- */

const selected = ref<string[]>([])

// Bỏ chọn những việc không còn (đã xoá / bị lọc mất)
watch(view.filtered, (list) => {
  const ids = new Set(list.map((t) => t.id))
  if (selected.value.some((id) => !ids.has(id))) selected.value = selected.value.filter((id) => ids.has(id))
})

const removing = ref<string[]>([])
const removeOpen = computed({
  get: () => removing.value.length > 0,
  set: (v) => {
    if (!v) removing.value = []
  },
})
const removeTitle = computed(() => {
  if (removing.value.length !== 1) return `Xoá ${removing.value.length} công việc?`
  const t = store.taskById(removing.value[0])
  return t ? `Xoá ${taskLabel(t)}?` : 'Xoá công việc?'
})

async function confirmRemove(): Promise<void> {
  const ids = [...removing.value]
  if (activeTask.value && ids.includes(activeTask.value.id)) closeTask()
  if (remoteTasks.value) {
    await actions.undoableAsync(
      ids.length === 1 ? 'Đã xoá công việc.' : `Đã xoá ${ids.length} công việc.`,
      ids,
      () => store.deleteTasksRemote(ids),
    )
    selected.value = selected.value.filter((id) => !ids.includes(id))
    return
  }
  actions.undoable(ids.length === 1 ? 'Đã xoá công việc.' : `Đã xoá ${ids.length} công việc.`, () => {
    store.deleteTasks(ids)
  })
  selected.value = selected.value.filter((id) => !ids.includes(id))
}

/* ---------------- Phím tắt ---------------- */

function onKey(event: KeyboardEvent): void {
  const t = event.target as HTMLElement
  // Ô tích (chọn dòng) không phải ô nhập chữ: vẫn nhận phím tắt
  const typing = t instanceof HTMLInputElement ? t.type !== 'checkbox' : !!t.closest('textarea, select, [contenteditable]')
  if (typing || t.closest('.tk-menu, [role="dialog"]')) return
  if (event.key === 'n' && !event.ctrlKey && !event.metaKey && !event.altKey && !creating.value) {
    event.preventDefault()
    openCreate()
  } else if (event.key === 'Escape' && selected.value.length && !activeTask.value) {
    selected.value = []
  }
}
onMounted(() => document.addEventListener('keydown', onKey))
onBeforeUnmount(() => document.removeEventListener('keydown', onKey))
</script>

<template>
  <div class="ws-page tasks">
    <header class="ws-page-header">
      <div>
        <p class="ws-eyebrow" data-test="tasks-eyebrow">
          Không gian làm việc / {{ store.projects.length }} nhóm, {{ store.tasks.value.length }} công việc
        </p>
        <h1 class="ws-title">Công việc</h1>
        <p class="ws-subtitle">{{ subtitle }}</p>
      </div>
      <BaseButton class="ws-btn-auto tasks__create" :disabled="!canCreate" title="Tạo công việc (phím N)" data-test="create-task" @click="openCreate()">
        <AppIcon name="plus" :size="18" :stroke-width="2.5" />
        Tạo công việc
      </BaseButton>
    </header>

    <p v-if="tasksLoading" role="status">Đang tải công việc…</p>
    <p v-else-if="taskNotice" role="alert">{{ taskNotice }}</p>
    <p v-else-if="!store.projects.length" role="status">
      {{ groups.groups.value.length ? 'Bạn không có quyền xem công việc trong các nhóm hiện tại.' : 'Hãy tạo hoặc tham gia một nhóm để bắt đầu giao việc.' }}
    </p>

    <TaskToolbar v-if="hasProjects">
      <template v-if="view.prefs.view === 'list' && selected.length" #bulk>
        <BulkBar v-model:selected="selected" @remove="removing = $event" />
      </template>
    </TaskToolbar>

    <TaskBoard v-if="hasProjects && view.prefs.view === 'board'" :active-id="activeTask?.id ?? null" @open="openTask" @create="openCreate" />
    <TaskList
      v-else-if="hasProjects"
      v-model:selected="selected"
      :active-id="activeTask?.id ?? null"
      @open="openTask"
      @create="openCreate"
      @remove="removing = $event"
    />

    <TaskDrawer v-if="activeTask" :task-id="activeTask.id" @close="closeTask" @remove="removing = $event" @open="openTask" />

    <CreateTaskModal v-model:open="creating" :defaults="createDefaults" @created="onCreated" />
    <ConfirmModal
      v-model:open="removeOpen"
      :title="removeTitle"
      description="Công việc cùng việc con và bình luận sẽ bị xoá. Bạn có thể hoàn tác ngay sau khi xoá."
      confirm-label="Xoá"
      danger
      @confirm="confirmRemove"
    />
  </div>
</template>

<style scoped>
.tasks__create :deep(.btn__label) {
  display: inline-flex;
  align-items: center;
  gap: 0.5rem;
}

@media (max-width: 40rem) {
  .tasks__create.ws-btn-auto {
    width: 100%;
  }
}
</style>
