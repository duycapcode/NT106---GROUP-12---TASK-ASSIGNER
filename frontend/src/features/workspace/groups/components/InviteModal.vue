<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import AppIcon from '@/shared/components/AppIcon.vue'
import BaseButton from '@/shared/components/BaseButton.vue'
import BaseModal from '../../components/BaseModal.vue'
import { useAuth } from '@/features/auth/composables/useAuth'
import { useToast } from '../../composables/useToast'
import { buildInviteUrl, useGroups } from '../useGroups'
import MemberSelect from './MemberSelect.vue'

const open = defineModel<boolean>('open', { required: true })
const props = defineProps<{ groupId: string }>()

const { isGuest } = useAuth()
const store = useGroups()
const toast = useToast()
const group = computed(() => store.group(props.groupId))
const picked = ref<string[]>([])
const code = ref('')
const hours = ref<number | null>(168)
const generating = ref(false)
const adding = ref(false)
let inviteAbort: AbortController | null = null

const existing = computed(() => group.value?.members.map((m) => m.userId) ?? [])
const link = computed(() => buildInviteUrl(code.value))
const canAdd = computed(() => (isGuest.value ? store.can(props.groupId, 'MANAGE_MEMBERS') : group.value?.ownerId === store.meId.value))

function firstUsableCode(): string {
  const now = Date.now()
  const invite = group.value?.invites.find(
    (i) => (!i.expiresAt || new Date(i.expiresAt).getTime() > now) && (i.maxUses === null || i.uses < i.maxUses),
  )
  return invite?.code ?? ''
}

watch(open, async (isOpen) => {
  inviteAbort?.abort()
  inviteAbort = null
  if (!isOpen) return

  picked.value = []
  code.value = firstUsableCode()
  if (isGuest.value || !canAdd.value) return

  const controller = new AbortController()
  inviteAbort = controller
  try {
    const r = await store.loadGroupInvites(props.groupId, controller.signal)
    if (controller.signal.aborted || inviteAbort !== controller || !open.value) return
    if (r.ok && !code.value) code.value = firstUsableCode()
  } finally {
    if (inviteAbort === controller) inviteAbort = null
  }
})

onBeforeUnmount(() => {
  inviteAbort?.abort()
  inviteAbort = null
})

async function generate(): Promise<void> {
  if (generating.value) return
  generating.value = true
  try {
    const r = await store.createInviteFromForm(props.groupId, { hours: hours.value, maxUses: null })
    if (r.ok) code.value = r.value
    else toast.show(r.error, 'error')
  } finally {
    generating.value = false
  }
}

async function copy(): Promise<void> {
  try {
    await navigator.clipboard.writeText(link.value)
    toast.show('Đã sao chép liên kết mời.')
  } catch {
    toast.show('Không sao chép được, hãy chọn và sao chép thủ công.', 'error')
  }
}

async function add(): Promise<void> {
  if (adding.value || !picked.value.length) return
  adding.value = true
  try {
    const r = await store.addMembersFromForm(props.groupId, picked.value)
    if (!r.ok) {
      toast.show(r.error, 'error')
      return
    }
    toast.show(r.value ? `Đã thêm ${r.value} thành viên vào ${group.value?.name}.` : 'Những người này đã ở trong nhóm.')
    open.value = false
  } finally {
    adding.value = false
  }
}
</script>

<template>
    <BaseModal
    v-model:open="open"
    :title="`Mời vào ${group?.name ?? 'nhóm'}`"
    :description="canAdd ? 'Thêm trực tiếp người trong danh bạ hoặc gửi liên kết mời.' : 'Tạo và gửi liên kết hoặc mã mời cho thành viên mới.'"
  >
    <MemberSelect v-if="canAdd" v-model="picked" :exclude="existing" label="Thêm người trong danh bạ" />

    <div class="link" :class="{ 'link--top': !canAdd }">
      <span class="ws-label">Liên kết mời</span>
      <div class="link__row">
        <input class="ws-input" :value="link || 'Chưa có liên kết'" readonly aria-label="Liên kết mời" data-test="invite-link" />
        <BaseButton v-if="link" variant="secondary" class="ws-btn-auto" @click="copy"><AppIcon name="copy" :size="16" /> Sao chép</BaseButton>
      </div>
      <div class="link__row link__row--small">
        <label for="inv-exp" class="link__label">Hết hạn sau</label>
        <select id="inv-exp" v-model="hours" class="ws-input link__select">
          <option :value="24">1 ngày</option>
          <option :value="168">7 ngày</option>
          <option :value="null">Không bao giờ</option>
        </select>
        <button type="button" class="link__new" :disabled="generating" data-test="invite-generate" @click="generate">
          <AppIcon name="link" :size="15" /> {{ generating ? 'Đang tạo…' : 'Tạo liên kết mới' }}
        </button>
      </div>
    </div>

    <template #footer>
      <BaseButton variant="secondary" class="ws-btn-auto" @click="open = false">Đóng</BaseButton>
      <BaseButton v-if="canAdd" class="ws-btn-auto" :loading="adding" :disabled="!picked.length || adding" data-test="invite-add" @click="add">
        Thêm {{ picked.length || '' }} người
      </BaseButton>
    </template>
  </BaseModal>
</template>

<style scoped>
.link {
  margin-top: 1.25rem;
  padding-top: 1.25rem;
  border-top: 1px solid var(--ws-border);
}

.link--top {
  margin-top: 0;
  padding-top: 0;
  border-top: 0;
}

.link__new:disabled {
  opacity: 0.6;
  cursor: not-allowed;
}

.link__row {
  display: flex;
  align-items: center;
  gap: 0.5rem;
}

.link__row :deep(.btn__label) {
  display: inline-flex;
  align-items: center;
  gap: 0.375rem;
}

.link__row--small {
  margin-top: 0.625rem;
}

.link__label {
  color: var(--ws-text-3);
  font-size: 0.8125rem;
  white-space: nowrap;
}

.link__select {
  width: auto;
  height: 2.25rem;
}

.link__new {
  display: inline-flex;
  align-items: center;
  gap: 0.375rem;
  margin-left: auto;
  padding: 0;
  border: 0;
  background: none;
  color: var(--ws-accent-text);
  font-size: 0.8125rem;
  font-weight: 700;
  cursor: pointer;
}
</style>
