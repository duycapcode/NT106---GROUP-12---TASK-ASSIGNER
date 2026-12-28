<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import AppIcon from '@/shared/components/AppIcon.vue'
import BaseButton from '@/shared/components/BaseButton.vue'
import ConfirmModal from '../components/ConfirmModal.vue'
import { useToast } from '../composables/useToast'
import { STATUS_LABELS } from '../data/constants'
import GroupIcon from '../groups/components/GroupIcon.vue'
import PersonAvatar from '../groups/components/PersonAvatar.vue'
import { useGroups } from '../groups/useGroups'
import { useTasks } from '../tasks/taskStore'
import type { Task } from '../types'
import { todayISO } from '../utils/format'
import EventModal from './components/EventModal.vue'
import { useCalendar, type CalendarEvent } from './useCalendar'

const route = useRoute()
const router = useRouter()
const toast = useToast()
const calendar = useCalendar()
const groups = useGroups()
const { tasks, projectOf, taskCode } = useTasks()

const WEEKDAYS = ['T2', 'T3', 'T4', 'T5', 'T6', 'T7', 'CN']
const monthFmt = new Intl.DateTimeFormat('vi-VN', { month: 'long', year: 'numeric' })
const dayFmt = new Intl.DateTimeFormat('vi-VN', { weekday: 'long', day: 'numeric', month: 'long' })

const today = calendar.today
const selected = ref(typeof route.query.date === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(route.query.date) ? route.query.date : today.value)
const cursor = ref(selected.value.slice(0, 7)) // YYYY-MM đang xem
const showTasks = ref(true)

watch(
  () => route.query.date,
  (d) => {
    if (typeof d === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(d)) {
      selected.value = d
      cursor.value = d.slice(0, 7)
    }
  },
)

function iso(d: Date): string {
  return todayISO(d)
}

function parse(day: string): Date {
  const [y, m, d] = day.split('-').map(Number)
  return new Date(y, m - 1, d)
}

const monthLabel = computed(() => {
  const [y, m] = cursor.value.split('-').map(Number)
  const label = monthFmt.format(new Date(y, m - 1, 1))
  return label.charAt(0).toUpperCase() + label.slice(1)
})

const tasksByDate = computed(() => {
  const map = new Map<string, Task[]>()
  for (const t of tasks.value) {
    if (!t.due) continue
    const list = map.get(t.due)
    if (list) list.push(t)
    else map.set(t.due, [t])
  }
  for (const list of map.values()) {
    list.sort((a, b) => (a.time ?? '99:99').localeCompare(b.time ?? '99:99') || a.key - b.key)
  }
  return map
})

/** 6 tuần × 7 ngày, bắt đầu từ thứ Hai. */
const cells = computed(() => {
  const [y, m] = cursor.value.split('-').map(Number)
  const first = new Date(y, m - 1, 1)
  const offset = (first.getDay() + 6) % 7
  const start = new Date(y, m - 1, 1 - offset)
  return Array.from({ length: 42 }, (_, i) => {
    const d = new Date(start.getFullYear(), start.getMonth(), start.getDate() + i)
    const key = iso(d)
    const dayEvs = calendar.eventsOn(key)
    const dayTks = showTasks.value ? (tasksByDate.value.get(key) ?? []) : []
    const shownEvents = dayEvs.slice(0, 2)
    const shownTasks = dayTks.slice(0, Math.max(0, 2 - shownEvents.length))
    const total = dayEvs.length + dayTks.length
    const more = Math.max(0, total - shownEvents.length - shownTasks.length)
    return {
      key,
      day: d.getDate(),
      inMonth: d.getMonth() === m - 1,
      events: dayEvs,
      tasks: dayTks,
      shownEvents,
      shownTasks,
      more,
      total,
    }
  })
})

function shiftMonth(delta: number): void {
  const [y, m] = cursor.value.split('-').map(Number)
  const d = new Date(y, m - 1 + delta, 1)
  cursor.value = iso(d).slice(0, 7)
}

function select(day: string): void {
  selected.value = day
  if (day.slice(0, 7) !== cursor.value) cursor.value = day.slice(0, 7)
  void router.replace({ query: { ...route.query, date: day } })
}

function goToday(): void {
  select(today.value)
}

const dayEvents = computed(() => calendar.eventsOn(selected.value))
const dayTasks = computed(() => (showTasks.value ? (tasksByDate.value.get(selected.value) ?? []) : []))
const selectedLabel = computed(() => {
  const label = dayFmt.format(parse(selected.value))
  return label.charAt(0).toUpperCase() + label.slice(1)
})
const upcoming = computed(() => calendar.events.value.filter((e) => e.date >= today.value).slice(0, 4))
const upcomingTasks = computed(() =>
  showTasks.value
    ? tasks.value
        .filter((t) => t.due && t.status !== 'done' && t.due >= today.value)
        .sort((a, b) => a.due.localeCompare(b.due) || (a.time ?? '99:99').localeCompare(b.time ?? '99:99') || a.key - b.key)
        .slice(0, 4)
    : [],
)

/* ----- Hộp thoại & thao tác ----- */
const modalOpen = ref(false)
const editingEvent = ref<CalendarEvent | null>(null)
const deleting = ref<CalendarEvent | null>(null)
const busyDelete = ref(false)
const creatingGroupId = ref<string | null>(null)
const sharingEventId = ref<string | null>(null)

const deleteOpen = computed({
  get: () => !!deleting.value,
  set: (v) => {
    if (!v && !busyDelete.value) deleting.value = null
  },
})

function openCreate(day = selected.value): void {
  editingEvent.value = null
  selected.value = day
  modalOpen.value = true
}

function openEdit(e: CalendarEvent): void {
  if (e.canEdit === false) return
  editingEvent.value = e
  modalOpen.value = true
}

async function remove(): Promise<void> {
  if (!deleting.value || busyDelete.value) return
  const target = deleting.value
  busyDelete.value = true
  try {
    const r = await calendar.deleteEventFromForm(target.id)
    if (!r.ok) {
      toast.show(r.error, 'error')
      return
    }
    toast.show('Đã xoá sự kiện. Nhóm liên kết (nếu có) vẫn được giữ lại.')
  } finally {
    busyDelete.value = false
    deleting.value = null
  }
}

async function createGroup(e: CalendarEvent): Promise<void> {
  if (creatingGroupId.value) return
  creatingGroupId.value = e.id
  try {
    const r = await calendar.createGroupForEventFromForm(e.id)
    if (!r.ok) {
      toast.show(r.error, 'error')
      return
    }
    toast.show(`Đã tạo nhóm “${e.title}”.`, 'success', { label: 'Mở nhóm', run: () => openGroup(r.value) })
  } finally {
    creatingGroupId.value = null
  }
}

async function shareEvent(e: CalendarEvent): Promise<void> {
  if (sharingEventId.value || !e.groupId) return
  sharingEventId.value = e.id
  try {
    const r = await calendar.shareEventToChatFromForm(e.id)
    if (!r.ok) {
      toast.show(r.error, 'error')
      return
    }
    const gid = e.groupId
    toast.show(`Đã chia sẻ sự kiện vào #${r.value.channelName}.`, 'success', {
      label: 'Mở nhóm',
      run: () => openGroup(gid),
    })
  } finally {
    sharingEventId.value = null
  }
}

function openGroup(groupId: string): void {
  void router.push({ name: 'team-channel', params: { groupId } })
}
</script>

<template>
  <div class="ws-page cal">
    <header class="ws-page-header">
      <div>
        <p class="ws-eyebrow">Lịch</p>
        <h1 class="ws-title">{{ monthLabel }}</h1>
      </div>
      <div class="cal__actions">
        <button
          type="button"
          class="cal__toggle"
          :class="{ 'is-on': showTasks }"
          :aria-pressed="showTasks"
          data-test="cal-toggle-tasks"
          @click="showTasks = !showTasks"
        >
          <AppIcon name="check-square" :size="15" />
          <span>Hạn việc</span>
        </button>
        <div class="cal__nav">
          <button type="button" class="ws-icon-btn" aria-label="Tháng trước" data-test="cal-prev" @click="shiftMonth(-1)">
            <AppIcon name="chevron-left" :size="18" />
          </button>
          <button type="button" class="cal__today" data-test="cal-today" @click="goToday">Hôm nay</button>
          <button type="button" class="ws-icon-btn" aria-label="Tháng sau" data-test="cal-next" @click="shiftMonth(1)">
            <AppIcon name="chevron-right" :size="18" />
          </button>
        </div>
        <BaseButton class="ws-btn-auto cal__create" data-test="cal-create" @click="openCreate()">
          <AppIcon name="plus" :size="18" /> Tạo sự kiện
        </BaseButton>
      </div>
    </header>

    <div class="cal__body">
      <section class="month" aria-label="Lịch tháng">
        <div class="month__weekdays" aria-hidden="true">
          <span v-for="w in WEEKDAYS" :key="w">{{ w }}</span>
        </div>
        <div class="month__grid" role="grid" data-test="cal-grid">
          <button
            v-for="c in cells"
            :key="c.key"
            type="button"
            role="gridcell"
            class="day"
            :class="{ 'is-out': !c.inMonth, 'is-today': c.key === today, 'is-selected': c.key === selected }"
            :aria-selected="c.key === selected"
            :aria-label="`${c.day}${c.total ? `, ${c.total} mục` : ''}`"
            :data-test="`day-${c.key}`"
            @click="select(c.key)"
            @dblclick="openCreate(c.key)"
          >
            <span class="day__num">{{ c.day }}</span>
            <span class="day__events">
              <span v-for="e in c.shownEvents" :key="e.id" class="day__event" :style="{ '--c': e.color }" :title="`${e.start} ${e.title}`">
                <AppIcon v-if="e.groupId" name="users" :size="10" />
                <span class="day__label"><span class="day__time">{{ e.start }}</span> {{ e.title }}</span>
              </span>
              <span
                v-for="t in c.shownTasks"
                :key="t.id"
                class="day__task"
                :class="{ 'is-done': t.status === 'done', 'is-late': t.status !== 'done' && t.due < today }"
                :style="{ '--c': projectOf(t.projectId)?.color ?? '#7060fa' }"
                :title="t.title"
              >
                <AppIcon name="check-square" :size="10" />
                <span class="day__label">{{ t.title }}</span>
              </span>
              <span v-if="c.more > 0" class="day__more">+{{ c.more }} mục</span>
            </span>
          </button>
        </div>
      </section>

      <aside class="agenda">
        <div v-if="calendar.notice.value" class="agenda__notice" role="status">
          <span>{{ calendar.notice.value }}</span>
          <button type="button" @click="void calendar.refreshEvents()">Thử lại</button>
        </div>

        <section class="agenda__card">
          <div class="agenda__head">
            <h2>{{ selectedLabel }}</h2>
            <button type="button" class="ws-icon-btn agenda__add" aria-label="Thêm sự kiện vào ngày này" @click="openCreate()">
              <AppIcon name="plus" :size="18" />
            </button>
          </div>
          <ul class="agenda__list" data-test="agenda">
            <li v-for="e in dayEvents" :key="e.id" class="ev" :style="{ '--c': e.color }" :data-test="`ev-${e.title}`">
              <div class="ev__top">
                <span class="ev__time">
                  {{ e.start }} – {{ e.end }}
                  <small v-if="e.crossesMidnight">(+1 ngày)</small>
                </span>
                <span v-if="e.canEdit !== false" class="ev__tools">
                  <button type="button" class="ev__tool" :aria-label="`Sửa ${e.title}`" @click="openEdit(e)"><AppIcon name="pencil" :size="15" /></button>
                  <button type="button" class="ev__tool ev__tool--danger" :aria-label="`Xoá ${e.title}`" @click="deleting = e">
                    <AppIcon name="trash" :size="15" />
                  </button>
                </span>
              </div>
              <h3 class="ev__title">{{ e.title }}</h3>
              <p v-if="e.createdBy && e.createdBy !== groups.meId.value && e.createdByName" class="ev__meta">
                <AppIcon name="user" :size="13" /> Tạo bởi {{ e.createdByName }}
              </p>
              <p v-if="e.location" class="ev__meta"><AppIcon name="target" :size="13" /> {{ e.location }}</p>
              <p v-if="e.description" class="ev__desc">{{ e.description }}</p>
              <div v-if="e.memberIds.length" class="ev__people">
                <PersonAvatar
                  v-for="id in e.memberIds.slice(0, 5)"
                  :key="id"
                  :person="groups.person(id)"
                  :size="26"
                  ring="var(--ws-surface-2)"
                  :title="groups.person(id).name"
                />
                <span>{{ e.memberIds.length }} thành viên</span>
              </div>
              <div v-if="e.groupId && groups.group(e.groupId)" class="ev__group-actions">
                <button
                  type="button"
                  class="ev__group"
                  :data-test="`open-group-${e.id}`"
                  @click="openGroup(e.groupId)"
                >
                  <GroupIcon :group="groups.group(e.groupId)!" :size="24" />
                  <span>Mở nhóm “{{ groups.group(e.groupId)!.name }}”</span>
                  <AppIcon name="chevron-right" :size="16" />
                </button>
                <button
                  v-if="groups.can(e.groupId, 'SEND_MESSAGES')"
                  type="button"
                  class="ev__share"
                  :disabled="sharingEventId === e.id"
                  :data-test="`share-event-${e.id}`"
                  @click="void shareEvent(e)"
                >
                  <AppIcon name="send" :size="14" />
                  <span>{{ sharingEventId === e.id ? 'Đang chia sẻ…' : 'Chia sẻ thẻ vào chat nhóm' }}</span>
                </button>
              </div>
              <p v-else-if="e.hasLinkedGroup" class="ev__group-note">
                <AppIcon name="lock" :size="14" /> Liên kết với nhóm (bạn không thuộc nhóm này)
              </p>
              <button
                v-else-if="e.canEdit !== false && e.memberIds.length"
                type="button"
                class="ev__group ev__group--new"
                :disabled="creatingGroupId === e.id"
                @click="void createGroup(e)"
              >
                <AppIcon name="users" :size="16" />
                <span>{{ creatingGroupId === e.id ? 'Đang tạo nhóm…' : 'Tạo nhóm cho sự kiện' }}</span>
                <AppIcon name="plus" :size="16" />
              </button>
            </li>
            <li v-if="!dayEvents.length" class="agenda__empty">
              {{ calendar.loading.value ? 'Đang tải sự kiện…' : 'Không có sự kiện.' }}
              <button v-if="!calendar.loading.value" type="button" @click="openCreate()">Tạo sự kiện</button>
            </li>
          </ul>
        </section>

        <section v-if="showTasks" class="agenda__card" data-test="day-tasks">
          <div class="agenda__head">
            <h2 class="agenda__sub" style="margin-bottom: 0">Hạn công việc</h2>
            <RouterLink :to="{ name: 'tasks' }" class="agenda__link">Mở Công việc</RouterLink>
          </div>
          <ul class="agenda__list" style="margin-top: 0.75rem">
            <li v-for="t in dayTasks" :key="t.id">
              <RouterLink
                :to="{ name: 'tasks', query: { task: taskCode(t) } }"
                class="dt"
                :class="{ 'is-done': t.status === 'done', 'is-late': t.status !== 'done' && t.due < today }"
                :style="{ '--c': projectOf(t.projectId)?.color ?? '#7060fa' }"
              >
                <div class="dt__top">
                  <span class="dt__status">
                    <template v-if="t.status !== 'done' && t.due < today">Quá hạn · </template>
                    {{ STATUS_LABELS[t.status] }}
                  </span>
                </div>
                <strong class="dt__title">{{ t.title }}</strong>
                <span class="dt__meta">
                  <template v-if="t.time">{{ t.time }} · </template>
                  {{ projectOf(t.projectId)?.name ?? 'Nhóm' }}
                </span>
              </RouterLink>
            </li>
            <li v-if="!dayTasks.length" class="agenda__empty">Không có việc đến hạn ngày này.</li>
          </ul>
        </section>

        <section class="agenda__card">
          <h2 class="agenda__sub">Sắp tới</h2>
          <ul class="up">
            <li v-for="e in upcoming" :key="e.id">
              <button type="button" class="up__item" @click="select(e.date)">
                <span class="up__date" :style="{ '--c': e.color }">
                  <small>Th{{ Number(e.date.slice(5, 7)) }}</small>{{ Number(e.date.slice(8)) }}
                </span>
                <span class="up__text">
                  <strong>{{ e.title }}</strong>
                  <small>{{ e.start }} – {{ e.end }}<template v-if="e.groupId"> · có nhóm</template></small>
                </span>
              </button>
            </li>
            <li v-if="!upcoming.length" class="agenda__empty">Chưa có sự kiện sắp tới.</li>
          </ul>

          <template v-if="showTasks && upcomingTasks.length">
            <h3 class="agenda__mini">Hạn việc sắp tới</h3>
            <ul class="up">
              <li v-for="t in upcomingTasks" :key="t.id">
                <RouterLink :to="{ name: 'tasks', query: { task: taskCode(t) } }" class="up__item">
                  <span class="up__date up__date--task" :style="{ '--c': projectOf(t.projectId)?.color ?? '#7060fa' }">
                    <small>Th{{ Number(t.due.slice(5, 7)) }}</small>{{ Number(t.due.slice(8)) }}
                  </span>
                  <span class="up__text">
                    <strong>{{ t.title }}</strong>
                    <small>{{ t.time ? `${t.time} · ` : '' }}{{ projectOf(t.projectId)?.name ?? 'Nhóm' }}</small>
                  </span>
                </RouterLink>
              </li>
            </ul>
          </template>
        </section>
      </aside>
    </div>

    <EventModal v-model:open="modalOpen" :event="editingEvent" :default-date="selected" />
    <ConfirmModal
      v-model:open="deleteOpen"
      :title="`Xoá “${deleting?.title}”?`"
      description="Sự kiện sẽ bị xoá khỏi Lịch. Nhóm đã tạo từ sự kiện vẫn được giữ."
      confirm-label="Xoá sự kiện"
      danger
      @confirm="void remove()"
    />
  </div>
</template>

<style scoped>
.cal {
  height: 100%;
  min-height: 44.5rem; /* đủ 6 tuần, mỗi ngày 2 mục; màn thấp hơn thì cả trang cuộn */
  padding-bottom: 0; /* cột bên phải tự cuộn, chừa chỗ ở .agenda */
}

.cal__actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 0.75rem;
}

.cal__toggle {
  display: inline-flex;
  align-items: center;
  gap: 0.375rem;
  height: 2.75rem;
  padding: 0 0.875rem;
  border: 1px solid var(--ws-border);
  border-radius: var(--ws-radius-sm);
  background: var(--ws-surface);
  color: var(--ws-text-2);
  font-size: 0.8125rem;
  font-weight: 600;
  cursor: pointer;
}

.cal__toggle.is-on {
  border-color: var(--ws-accent);
  background: color-mix(in srgb, var(--ws-accent) 12%, var(--ws-surface));
  color: var(--ws-accent-text);
}

.cal__nav {
  display: flex;
  align-items: center;
  gap: 0.375rem;
}

.cal__today {
  height: 2.75rem;
  padding: 0 1rem;
  border: 1px solid var(--ws-border);
  border-radius: var(--ws-radius-sm);
  background: var(--ws-surface);
  color: var(--ws-text);
  font-size: 0.875rem;
  font-weight: 600;
  cursor: pointer;
}

.cal__today:hover {
  background: var(--ws-surface-2);
}

.cal__create :deep(.btn__label) {
  display: inline-flex;
  align-items: center;
  gap: 0.375rem;
}

.cal__body {
  display: grid;
  flex: 1;
  grid-template-columns: minmax(0, 1fr) minmax(18rem, 23rem);
  grid-template-rows: minmax(auto, 1fr); /* không thấp hơn 6 tuần của tháng; thiếu chỗ thì cả trang cuộn */
  gap: var(--ws-gap);
  min-height: 0;
}

.month {
  display: flex;
  flex-direction: column;
  padding: 0.75rem;
  border: 1px solid var(--ws-border);
  border-radius: var(--ws-radius);
  background: var(--ws-surface);
}

.month__weekdays {
  display: grid;
  grid-template-columns: repeat(7, minmax(0, 1fr));
  padding: 0.25rem 0 0.5rem;
  color: var(--ws-text-3);
  font-size: 0.75rem;
  font-weight: 800;
  letter-spacing: 0.06em;
  text-align: center;
}

.month__grid {
  display: grid;
  flex: 1;
  grid-template-columns: repeat(7, minmax(0, 1fr));
  grid-auto-rows: minmax(4.75rem, 1fr);
  gap: 0.375rem;
}

.day {
  display: flex;
  flex-direction: column;
  gap: 0.25rem;
  min-width: 0;
  padding: 0.375rem;
  border: 1.5px solid transparent;
  border-radius: 0.75rem;
  background: var(--ws-surface-2);
  color: var(--ws-text);
  text-align: left;
  cursor: pointer;
  transition:
    border-color 0.15s ease,
    background-color 0.15s ease;
}

.day:hover {
  border-color: var(--ws-border-strong);
}

.day.is-out {
  background: transparent;
  color: var(--ws-text-3);
}

.day.is-selected {
  border-color: var(--ws-accent);
  background: color-mix(in srgb, var(--ws-accent) 12%, var(--ws-surface-2));
}

.day__num {
  display: grid;
  place-items: center;
  width: 1.75rem;
  height: 1.75rem;
  border-radius: 50%;
  font-size: 0.8125rem;
  font-weight: 700;
}

.day.is-today .day__num {
  background: var(--ws-accent-grad);
  color: #fff;
}

.day__events {
  display: flex;
  flex-direction: column;
  gap: 2px;
  min-width: 0;
}

.day__event,
.day__task {
  display: flex;
  align-items: center;
  gap: 0.25rem;
  overflow: hidden;
  padding: 0.125rem 0.375rem;
  border-left: 3px solid var(--c);
  border-radius: 0.3125rem;
  font-size: 0.6875rem;
  font-weight: 600;
  white-space: nowrap;
}

/* text-overflow không có tác dụng với chữ nằm thẳng trong khung flex */
.day__label {
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
}

.day__event {
  background: color-mix(in srgb, var(--c) 20%, transparent);
}

.day__task {
  border-left-style: dashed;
  background: color-mix(in srgb, var(--c) 11%, var(--ws-surface));
  color: var(--ws-text-2);
}

.day__task.is-done {
  opacity: 0.55;
  text-decoration: line-through;
}

.day__task.is-late {
  border-left-color: var(--ws-danger);
  color: var(--ws-danger);
}

.day__event :deep(svg),
.day__task :deep(svg) {
  flex: none;
}

.day__more {
  padding-left: 0.375rem;
  color: var(--ws-text-3);
  font-size: 0.6875rem;
}

.agenda {
  display: flex;
  flex-direction: column;
  gap: var(--ws-gap);
  min-height: 0;
  padding-bottom: 5.5rem;
  overflow-y: auto;
}

.agenda__notice {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 0.5rem;
  padding: 0.625rem 0.875rem;
  border: 1px solid color-mix(in srgb, var(--ws-danger) 40%, transparent);
  border-radius: var(--ws-radius-sm);
  background: color-mix(in srgb, var(--ws-danger) 12%, transparent);
  color: var(--ws-danger);
  font-size: 0.8125rem;
}

.agenda__notice button {
  flex: none;
  padding: 0.25rem 0.5rem;
  border: 1px solid currentColor;
  border-radius: 0.375rem;
  background: none;
  color: inherit;
  font-size: 0.75rem;
  font-weight: 700;
  cursor: pointer;
}

.agenda__card {
  padding: 1rem;
  border: 1px solid var(--ws-border);
  border-radius: var(--ws-radius);
  background: var(--ws-surface);
}

.agenda__head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 0.5rem;
  margin-bottom: 0.75rem;
}

.agenda__head h2,
.agenda__sub {
  margin: 0;
  font-size: 1.0625rem;
}

.agenda__sub {
  margin-bottom: 0.75rem;
}

.agenda__mini {
  margin: 0.875rem 0 0.5rem;
  padding-top: 0.75rem;
  border-top: 1px solid var(--ws-border);
  color: var(--ws-text-2);
  font-size: 0.8125rem;
  font-weight: 700;
}

.agenda__link {
  color: var(--ws-accent-text);
  font-size: 0.8125rem;
  font-weight: 600;
  text-decoration: none;
}

.agenda__link:hover {
  text-decoration: underline;
}

.agenda__add {
  width: 2.25rem;
  height: 2.25rem;
}

.agenda__list,
.up {
  display: flex;
  flex-direction: column;
  gap: 0.625rem;
  margin: 0;
  padding: 0;
  list-style: none;
}

.agenda__empty {
  color: var(--ws-text-3);
  font-size: 0.875rem;
}

.agenda__empty button {
  padding: 0;
  border: 0;
  background: none;
  color: var(--ws-accent-text);
  font-weight: 700;
  cursor: pointer;
}

.ev {
  padding: 0.75rem 0.875rem;
  border-left: 4px solid var(--c);
  border-radius: 0.75rem;
  background: var(--ws-surface-2);
}

.ev__top {
  display: flex;
  align-items: center;
  justify-content: space-between;
}

.ev__time {
  color: color-mix(in srgb, var(--c) 65%, var(--ws-text));
  font-size: 0.8125rem;
  font-weight: 700;
}

.ev__time small {
  font-weight: 600;
  opacity: 0.85;
}

.ev__tools {
  display: flex;
  gap: 0.125rem;
}

.ev__tool {
  display: grid;
  place-items: center;
  width: 1.75rem;
  height: 1.75rem;
  padding: 0;
  border: 0;
  border-radius: 0.375rem;
  background: none;
  color: var(--ws-text-3);
  cursor: pointer;
}

.ev__tool:hover {
  background: var(--ws-surface-3);
  color: var(--ws-text);
}

.ev__tool--danger:hover {
  color: var(--ws-danger);
}

.ev__title {
  margin: 0.25rem 0 0;
  font-size: 1rem;
}

.ev__meta,
.ev__desc {
  display: flex;
  align-items: center;
  gap: 0.375rem;
  margin: 0.25rem 0 0;
  color: var(--ws-text-2);
  font-size: 0.8125rem;
}

.ev__people {
  display: flex;
  align-items: center;
  margin-top: 0.625rem;
}

.ev__people > * + * {
  margin-left: -6px;
}

.ev__people span {
  margin-left: 0.625rem;
  color: var(--ws-text-3);
  font-size: 0.75rem;
}

.ev__group-actions {
  display: flex;
  flex-direction: column;
  gap: 0.375rem;
  margin-top: 0.75rem;
}

.ev__group {
  display: flex;
  align-items: center;
  gap: 0.5rem;
  width: 100%;
  padding: 0.5rem 0.625rem;
  border: 1px solid var(--ws-border-strong);
  border-radius: 0.625rem;
  background: var(--ws-surface);
  color: var(--ws-text);
  font-size: 0.8125rem;
  font-weight: 600;
  text-align: left;
  cursor: pointer;
}

.ev__group:not(.ev__group-actions .ev__group) {
  margin-top: 0.75rem;
}

.ev__group span {
  flex: 1;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.ev__group:hover:not(:disabled) {
  border-color: var(--ws-accent);
}

.ev__group:disabled,
.ev__share:disabled {
  opacity: 0.65;
  cursor: wait;
}

.ev__group--new {
  border-style: dashed;
  color: var(--ws-accent-text);
}

.ev__share {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 0.375rem;
  padding: 0.375rem 0.625rem;
  border: 1px dashed var(--ws-border-strong);
  border-radius: 0.5rem;
  background: transparent;
  color: var(--ws-accent-text);
  font-size: 0.75rem;
  font-weight: 600;
  cursor: pointer;
}

.ev__share:hover:not(:disabled) {
  border-color: var(--ws-accent);
  background: color-mix(in srgb, var(--ws-accent) 8%, transparent);
}

.ev__group-note {
  display: flex;
  align-items: center;
  gap: 0.375rem;
  margin: 0.625rem 0 0;
  color: var(--ws-text-3);
  font-size: 0.75rem;
}

.dt {
  display: flex;
  flex-direction: column;
  gap: 0.25rem;
  padding: 0.625rem 0.75rem;
  border: 1px solid var(--ws-border);
  border-left: 3px dashed var(--c);
  border-radius: 0.625rem;
  background: var(--ws-surface-2);
  color: var(--ws-text);
  text-decoration: none;
}

.dt:hover {
  border-color: var(--ws-accent);
}

.dt.is-done {
  opacity: 0.65;
}

.dt.is-late {
  border-left-color: var(--ws-danger);
}

.dt__top {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 0.5rem;
  font-size: 0.75rem;
}

.dt__status {
  color: var(--ws-text-2);
  font-weight: 600;
}

.dt.is-late .dt__status {
  color: var(--ws-danger);
}

.dt__title {
  overflow-wrap: anywhere;
  font-size: 0.875rem;
}

.dt__meta {
  color: var(--ws-text-3);
  font-size: 0.75rem;
}

.up__item {
  display: flex;
  align-items: center;
  gap: 0.75rem;
  width: 100%;
  padding: 0.375rem;
  border: 0;
  border-radius: 0.625rem;
  background: none;
  color: var(--ws-text);
  text-align: left;
  text-decoration: none;
  cursor: pointer;
}

.up__item:hover {
  background: var(--ws-surface-2);
}

.up__date {
  display: grid;
  flex: none;
  place-items: center;
  width: 2.75rem;
  height: 2.75rem;
  border-radius: 0.75rem;
  background: color-mix(in srgb, var(--c) 20%, transparent);
  color: color-mix(in srgb, var(--c) 65%, var(--ws-text));
  font-size: 1rem;
  font-weight: 800;
  line-height: 1;
}

.up__date--task {
  border: 1px dashed color-mix(in srgb, var(--c) 55%, transparent);
}

.up__date small {
  font-size: 0.5625rem;
  text-transform: uppercase;
}

.up__text {
  display: flex;
  flex-direction: column;
  min-width: 0;
}

.up__text strong {
  overflow: hidden;
  font-size: 0.875rem;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.up__text small {
  color: var(--ws-text-3);
  font-size: 0.75rem;
}

/* Ô ngày hẹp vì có cột bên phải: nhường chỗ cho tên việc (giờ và biểu tượng vẫn có ở cột bên) */
@media (min-width: 72.01rem) and (max-width: 96rem) {
  .cal__body {
    grid-template-columns: minmax(0, 1fr) 17rem;
  }

  .day__event,
  .day__task {
    padding-inline: 0.25rem 0.125rem;
  }

  .day__event :deep(svg),
  .day__task :deep(svg),
  .day__time {
    display: none;
  }
}

@media (max-width: 72rem) {
  .cal {
    height: auto;
  }

  .cal__body {
    grid-template-columns: minmax(0, 1fr);
  }

  .agenda {
    overflow: visible;
  }
}

@media (max-width: 40rem) {
  .month {
    padding: 0.375rem;
  }

  .month__grid {
    grid-auto-rows: minmax(3.25rem, 1fr);
    gap: 0.25rem;
  }

  .day__event,
  .day__task {
    padding: 0;
    border-left-width: 0;
    background: var(--c);
    color: transparent;
    height: 4px;
    font-size: 0;
  }
}
</style>
