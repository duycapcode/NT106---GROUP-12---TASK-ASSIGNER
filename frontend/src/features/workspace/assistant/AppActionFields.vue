<script setup lang="ts">
import { computed } from 'vue'
import { useGroups } from '../groups/useGroups'
import { isHiddenChannel } from '../groups/features'
import { subtaskTitles, type AppCommand, type AppLookup, type PersonRef } from './appActions'

/* =============================================================
 * Các ô sửa được trên thẻ xác nhận cho lệnh về việc con, nhóm, kênh, tin nhắn, lịch.
 * draft là bản nháp của thẻ (AssistantActionCard), sửa thẳng vào đó.
 * ============================================================= */

const props = defineProps<{ people: PersonRef[]; editable: boolean; at: AppLookup }>()
const draft = defineModel<AppCommand>({ required: true })

const groups = useGroups()
const channels = computed(() => {
  const c = draft.value
  const g = 'groupId' in c && c.groupId ? groups.group(c.groupId) : undefined
  return (g?.channels ?? []).filter((x) => x.type !== 'voice' && !isHiddenChannel(x))
})
const groupId = computed({
  get: () => ('groupId' in draft.value ? draft.value.groupId : null),
  set: (id) => {
    const c = draft.value
    if (!('groupId' in c) || !id) return
    c.groupId = id
    // Đổi nhóm thì kênh cũ không còn đúng
    if (c.kind === 'message') c.channelId = channels.value.find((x) => x.type === 'text')?.id ?? null
  },
})
const pickGroup = computed(() => ['group-rename', 'group-add', 'group-invite', 'channel-create', 'message'].includes(draft.value.kind))
const members = computed(() => ('members' in draft.value ? draft.value.members : null))
const others = computed(() => props.people.filter((p) => !members.value?.some((m) => m.id === p.id)))

function addMember(e: Event) {
  const el = e.target as HTMLSelectElement
  const p = props.people.find((x) => x.id === el.value)
  if (p) members.value?.push({ id: p.id, name: p.name })
  el.value = ''
}
</script>

<template>
  <div class="card__grid">
    <p v-if="'taskId' in draft" class="card__task">{{ at.task(draft.taskId)?.title ?? 'Công việc không còn nữa' }}</p>
    <p v-if="draft.kind === 'channel-rename' || draft.kind === 'channel-delete'" class="card__task">
      {{ at.channelName(draft.groupId, draft.channelId) ?? 'Kênh không còn nữa' }}
      <small>· nhóm {{ at.groupName(draft.groupId) }}</small>
    </p>

    <template v-if="draft.kind === 'subtasks'">
      <div v-for="(_, i) in draft.items" :key="i" class="card__item">
        <input v-model="draft.items[i]" maxlength="200" :aria-label="`Việc con ${i + 1}`" :disabled="!editable" data-test="action-subtask" />
        <button v-if="editable" type="button" class="card__x" :aria-label="`Bỏ việc con ${i + 1}`" @click="draft.items.splice(i, 1)">×</button>
      </div>
      <button v-if="editable && draft.items.length < 30" type="button" class="card__more" data-test="action-subtask-add" @click="draft.items.push('')">+ Thêm việc con</button>
    </template>

    <template v-else-if="draft.kind === 'subtask-update' || draft.kind === 'subtask-delete'">
      <ul class="card__list"><li v-for="t in subtaskTitles(draft, at)" :key="t">{{ t }}</li></ul>
      <template v-if="draft.kind === 'subtask-update'">
        <label v-if="draft.title !== undefined">Tên mới
          <input v-model="draft.title" maxlength="200" :disabled="!editable" />
        </label>
        <label v-else>Chuyển thành
          <select v-model="draft.done" :disabled="!editable">
            <option :value="true">Xong</option>
            <option :value="false">Chưa xong</option>
          </select>
        </label>
      </template>
    </template>

    <label v-if="draft.kind === 'event'">Tên sự kiện
      <input v-model="draft.title" maxlength="60" :disabled="!editable" />
    </label>

    <label v-if="pickGroup">Nhóm
      <select v-model="groupId" :disabled="!editable" data-test="action-group">
        <option :value="null" disabled>Chọn nhóm…</option>
        <option v-for="g in groups.groups.value" :key="g.id" :value="g.id">{{ g.name }}</option>
      </select>
    </label>
    <label v-if="draft.kind === 'message'">Kênh
      <select v-model="draft.channelId" :disabled="!editable" data-test="action-channel">
        <option :value="null" disabled>Chọn kênh…</option>
        <option v-for="c in channels" :key="c.id" :value="c.id">{{ c.name }}</option>
      </select>
    </label>
    <label v-if="draft.kind === 'group-create' || draft.kind === 'group-rename' || draft.kind === 'channel-create' || draft.kind === 'channel-rename'">
      {{ draft.kind === 'group-create' ? 'Tên nhóm' : draft.kind === 'channel-create' ? 'Tên kênh' : 'Tên mới' }}
      <input v-model="draft.name" :maxlength="draft.kind.startsWith('channel') ? 40 : 60" :disabled="!editable" data-test="action-name" />
    </label>
    <label v-if="draft.kind === 'channel-create'">Loại kênh
      <select v-model="draft.channelType" :disabled="!editable">
        <option value="text">Chat thường</option>
        <option value="announcement">Thông báo</option>
      </select>
    </label>
    <label v-if="draft.kind === 'message' || draft.kind === 'comment'">{{ draft.kind === 'message' ? 'Nội dung tin nhắn' : 'Nội dung bình luận' }}
      <textarea v-model="draft.text" rows="3" maxlength="2000" :disabled="!editable" data-test="action-text" />
    </label>

    <template v-if="draft.kind === 'event'">
      <label>Ngày
        <input v-model="draft.date" type="date" :disabled="!editable" data-test="action-date" />
      </label>
      <div class="card__row">
        <label>Bắt đầu <input v-model="draft.start" type="time" :disabled="!editable" /></label>
        <label>Kết thúc <input v-model="draft.end" type="time" :disabled="!editable" /></label>
      </div>
      <label>Địa điểm
        <input v-model="draft.location" maxlength="200" :disabled="!editable" />
      </label>
    </template>

    <template v-if="members">
      <ul v-if="members.length" class="card__people" aria-label="Người được mời">
        <li v-for="(m, i) in members" :key="m.id">
          {{ m.name }}
          <button v-if="editable" type="button" class="card__x" :aria-label="`Bỏ ${m.name}`" @click="members.splice(i, 1)">×</button>
        </li>
      </ul>
      <select v-if="editable && others.length" aria-label="Thêm người" data-test="action-add-member" @change="addMember">
        <option value="">+ Thêm người…</option>
        <option v-for="p in others" :key="p.id" :value="p.id">{{ p.name }}</option>
      </select>
    </template>

    <p v-if="editable && draft.kind === 'channel-delete'" class="card__warn">Xoá rồi thì mọi tin nhắn trong kênh mất luôn.</p>
    <p v-if="editable && draft.kind === 'subtask-delete'" class="card__warn">Xoá rồi thì không lấy lại được. Công việc lớn vẫn còn.</p>
  </div>
</template>
