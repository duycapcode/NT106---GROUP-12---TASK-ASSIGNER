<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import AppIcon from '@/shared/components/AppIcon.vue'
import ConfirmModal from '../../components/ConfirmModal.vue'
import ToggleSwitch from '../../components/ToggleSwitch.vue'
import { useCalendar } from '../../calendar/useCalendar'
import { useToast } from '../../composables/useToast'
import { toAvatarBlob, validateAvatar } from '../../utils/image'
import { GROUP_COLORS } from '../data'
import { formatDate } from '../format'
import { isHiddenChannel } from '../features'
import { useGroups } from '../useGroups'
import type { Group } from '../types'
import GroupIcon from '../components/GroupIcon.vue'

const props = defineProps<{ group: Group }>()
const store = useGroups()
const toast = useToast()
const { events } = useCalendar()

const name = ref('')
const description = ref('')
const color = ref('')
const isPublic = ref(false)
const saving = ref(false)
const avatarSaving = ref(false)
const avatarInput = ref<HTMLInputElement | null>(null)
const deleteOpen = ref(false)
const leaveOpen = ref(false)

function reset(): void {
  name.value = props.group.name
  description.value = props.group.description
  color.value = props.group.color
  isPublic.value = !!props.group.isPublic
}
watch(() => props.group.id, reset, { immediate: true })

const canEdit = computed(() => store.canEditGroupInfo(props.group.id))
const isOwner = computed(() => props.group.ownerId === store.meId.value)
const dirty = computed(() =>
  name.value !== props.group.name ||
  description.value !== props.group.description ||
  color.value !== props.group.color ||
  isPublic.value !== !!props.group.isPublic,
)
const linkedEvent = computed(() => events.value.find((e) => e.id === props.group.eventId || e.groupId === props.group.id))
const muted = computed({
  get: () => !!props.group.muted,
  set: (v) => {
    void store.toggleGroupMuteFromForm(props.group.id, v).then((r) => {
      if (!r.ok) toast.show(r.error, 'error')
    })
  },
})

async function save(): Promise<void> {
  if (!canEdit.value || saving.value || !dirty.value) return
  const target = props.group
  saving.value = true
  try {
    const r = await store.saveGroupInfo(target.id, {
      name: name.value,
      description: description.value,
      color: color.value,
      isPublic: isPublic.value,
    })
    if (props.group !== target || store.group(target.id) !== target) return
    if (!r.ok) {
      toast.show(r.error, 'error')
      return
    }
    reset()
    toast.show('Đã lưu thông tin nhóm.')
  } finally {
    saving.value = false
  }
}

async function onAvatarPick(event: Event): Promise<void> {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  if (!file || !canEdit.value || avatarSaving.value) return
  const err = validateAvatar(file)
  if (err) {
    toast.show(err, 'error')
    return
  }
  const target = props.group
  avatarSaving.value = true
  try {
    const processed = await toAvatarBlob(file)
    const r = await store.saveGroupAvatar(target.id, processed.blob, processed.dataUrl)
    if (props.group !== target || store.group(target.id) !== target) return
    if (!r.ok) toast.show(r.error, 'error')
    else toast.show('Đã cập nhật ảnh đại diện nhóm.')
  } catch {
    toast.show('Không đọc được ảnh này. Hãy thử ảnh khác.', 'error')
  } finally {
    avatarSaving.value = false
  }
}

async function removeAvatar(): Promise<void> {
  if (!canEdit.value || avatarSaving.value || !props.group.avatarUrl) return
  const target = props.group
  avatarSaving.value = true
  try {
    const r = await store.saveGroupAvatar(target.id, null)
    if (props.group !== target || store.group(target.id) !== target) return
    if (!r.ok) toast.show(r.error, 'error')
    else toast.show('Đã gỡ ảnh đại diện nhóm.')
  } finally {
    avatarSaving.value = false
  }
}

async function destroy(): Promise<void> {
  const { id, name } = props.group
  const actor = store.meId.value
  if (store.isDeleting(id)) return
  const r = await store.deleteFromForm(id)
  if (actor !== store.meId.value) return
  if (!r.ok) {
    toast.show(r.error, 'error')
    return
  }
  toast.show(`Đã xoá nhóm “${name}”.`)
  // GroupSettingsView tự chuyển trang khi nhóm không còn trong danh sách.
}

watch(() => props.group.id, () => {
  leaveOpen.value = false
  deleteOpen.value = false
})

async function leave(): Promise<void> {
  const { id, name } = props.group
  const actor = store.meId.value
  if (store.isLeaving(id)) return
  const r = await store.leaveFromForm(id)
  if (actor !== store.meId.value) return
  if (!r.ok) toast.show(r.error, 'error')
  else toast.show(`Bạn đã rời “${name}”.`)
  // GroupSettingsView tự chuyển trang khi nhóm không còn trong danh sách.
}
</script>

<template>
  <div>
    <header class="gs-head">
      <div>
        <h1 class="gs-title">Tổng quan nhóm</h1>
        <p class="gs-desc">Tạo ngày {{ formatDate(group.createdAt) }} · {{ group.members.length }} thành viên · {{ group.channels.filter((c) => !isHiddenChannel(c)).length }} kênh</p>
      </div>
    </header>

    <section class="gs-card">
      <div class="ov">
        <div class="ov__avatar">
          <GroupIcon :group="{ name: name || group.name, color, icon: group.icon, avatarUrl: group.avatarUrl }" :size="88" />
          <div v-if="canEdit" class="ov__avatar-actions">
            <button type="button" class="gs-btn gs-btn--sm" :disabled="avatarSaving" @click="avatarInput?.click()">
              {{ avatarSaving ? 'Đang lưu…' : 'Đổi ảnh' }}
            </button>
            <button v-if="group.avatarUrl" type="button" class="ov__avatar-rm" :disabled="avatarSaving" @click="removeAvatar">
              Gỡ ảnh
            </button>
            <input ref="avatarInput" type="file" accept="image/jpeg,image/png" class="visually-hidden" tabindex="-1" @change="onAvatarPick" />
          </div>
        </div>
        <fieldset class="ov__fields" :disabled="!canEdit || saving">
          <div>
            <label class="ws-label" for="ov-name">Tên nhóm</label>
            <input id="ov-name" v-model="name" class="ws-input" maxlength="60" data-test="ov-name" />
          </div>
          <div>
            <label class="ws-label" for="ov-desc">Mô tả</label>
            <textarea id="ov-desc" v-model="description" class="ws-input" maxlength="160" rows="2" />
          </div>
          <div>
            <span class="ws-label">Màu nhóm</span>
            <div class="gs-colors">
              <button
                v-for="c in GROUP_COLORS"
                :key="c"
                type="button"
                class="gs-swatch"
                :class="{ 'is-on': color === c }"
                :style="{ background: c }"
                :aria-label="`Màu ${c}`"
                :aria-pressed="color === c"
                @click="color = c"
              >
                <AppIcon v-if="color === c" name="check" :size="14" :stroke-width="3" />
              </button>
            </div>
          </div>
          <div class="gs-row ov__public">
            <div class="gs-row__text">
              <strong>Nhóm công khai</strong>
              <small>Hiển thị nhóm trong mục Khám phá để mọi người tham gia không cần mã mời.</small>
            </div>
            <ToggleSwitch v-model="isPublic" label="Nhóm công khai" data-test="ov-public" />
          </div>
        </fieldset>
      </div>
      <p v-if="!canEdit" class="gs-notice" style="margin-top: 1rem"><AppIcon name="lock" :size="16" /> Bạn chỉ có quyền xem thông tin nhóm.</p>
      <div v-if="canEdit && dirty" class="gs-savebar" data-test="ov-savebar" :aria-busy="saving">
        <p role="status">{{ saving ? 'Đang lưu…' : 'Bạn có thay đổi chưa lưu.' }}</p>
        <button type="button" class="gs-btn gs-btn--sm" :disabled="saving" @click="reset">Đặt lại</button>
        <button type="button" class="gs-btn gs-btn--primary gs-btn--sm" data-test="ov-save" :disabled="saving" @click="save">Lưu thay đổi</button>
      </div>
    </section>

    <section v-if="linkedEvent" class="gs-card">
      <h2 class="gs-card__title">Sự kiện liên kết</h2>
      <p class="gs-card__desc">Nhóm này được tạo cùng một sự kiện trong Lịch. Người có quyền quản lý thành viên khi thêm người vào sự kiện có thể đồng bộ họ vào nhóm.</p>
      <RouterLink :to="{ name: 'calendar', query: { date: linkedEvent.date } }" class="event">
        <AppIcon name="calendar" :size="18" />
        <strong>{{ linkedEvent.title }}</strong>
        <span>{{ linkedEvent.date.split('-').reverse().join('/') }} · {{ linkedEvent.start }} – {{ linkedEvent.end }}</span>
      </RouterLink>
    </section>

    <section class="gs-card">
      <div class="gs-row">
        <div class="gs-row__text">
          <strong>Tắt thông báo nhóm</strong>
          <small>Không hiện số tin chưa đọc của nhóm trên thanh bên.</small>
        </div>
        <ToggleSwitch v-model="muted" label="Tắt thông báo nhóm" />
      </div>
    </section>

    <section class="gs-card danger">
      <div class="gs-row">
        <div class="gs-row__text">
          <strong>{{ isOwner ? 'Xoá nhóm' : 'Rời nhóm' }}</strong>
          <small>{{ isOwner ? 'Xoá vĩnh viễn nhóm, mọi kênh và tin nhắn. Không thể hoàn tác.' : 'Bạn sẽ không còn thấy kênh và tin nhắn của nhóm.' }}</small>
        </div>
        <button
          v-if="isOwner"
          type="button"
          class="gs-btn gs-btn--danger"
          data-test="group-delete"
          :disabled="store.isDeleting(group.id)"
          @click="deleteOpen = true"
        >
          <AppIcon name="trash" :size="15" /> {{ store.isDeleting(group.id) ? 'Đang xoá nhóm…' : 'Xoá nhóm' }}
        </button>
        <button
          v-else type="button" class="gs-btn gs-btn--danger" data-test="group-leave"
          :disabled="store.isLeaving(group.id)" @click="leaveOpen = true"
        >
          <AppIcon name="log-out" :size="15" /> {{ store.isLeaving(group.id) ? 'Đang rời nhóm…' : 'Rời nhóm' }}
        </button>
      </div>
    </section>

    <ConfirmModal
      v-model:open="deleteOpen"
      :title="`Xoá “${group.name}”?`"
      description="Toàn bộ kênh, tin nhắn, công việc, vai trò và lời mời sẽ bị xoá vĩnh viễn."
      confirm-label="Xoá nhóm"
      danger
      @confirm="destroy"
    />
    <ConfirmModal
      v-model:open="leaveOpen" :title="`Rời “${group.name}”?`"
      description="Bạn sẽ mất quyền xem kênh và công việc của nhóm. Bạn có thể tham gia lại bằng mã mời còn hiệu lực."
      confirm-label="Rời nhóm" danger @confirm="leave"
    />
  </div>
</template>

<style scoped>
.ov {
  display: flex;
  align-items: flex-start;
  gap: 1.5rem;
}

.ov__avatar {
  display: flex;
  flex: none;
  flex-direction: column;
  align-items: center;
  gap: 0.625rem;
}

.ov__avatar-actions {
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 0.375rem;
}

.ov__avatar-rm {
  padding: 0;
  border: 0;
  background: none;
  color: var(--ws-text-3);
  font: inherit;
  font-size: 0.78125rem;
  cursor: pointer;
}

.ov__avatar-rm:hover:not(:disabled) {
  color: var(--ws-danger);
}

.ov__avatar-rm:disabled {
  opacity: 0.5;
  cursor: not-allowed;
}

.ov__fields {
  display: flex;
  flex: 1;
  flex-direction: column;
  gap: 1rem;
  min-width: 0;
  margin: 0;
  padding: 0;
  border: 0;
}

.event {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 0.625rem;
  padding: 0.75rem 1rem;
  border-radius: 0.75rem;
  background: var(--ws-surface-2);
  color: var(--ws-text);
  text-decoration: none;
}

.event:hover {
  background: var(--ws-surface-3);
}

.event svg {
  color: var(--ws-idle);
}

.event span {
  color: var(--ws-text-3);
  font-size: 0.875rem;
}

.ov__public {
  padding: 0.75rem 0 0;
  border-top: 1px solid var(--ws-border);
}

.danger {
  border-color: color-mix(in srgb, var(--ws-danger) 35%, transparent);
}

@media (max-width: 40rem) {
  .ov {
    flex-direction: column;
  }
}
</style>
