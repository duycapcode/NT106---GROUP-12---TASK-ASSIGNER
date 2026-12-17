<script setup lang="ts">
import { computed, ref, shallowRef, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import AppIcon from '@/shared/components/AppIcon.vue'
import BaseButton from '@/shared/components/BaseButton.vue'
import type { InvitePreview } from '@/services/ProjectService'
import { useToast } from '../../composables/useToast'
import GroupIcon from '../components/GroupIcon.vue'
import { formatDate } from '../format'
import { useGroups } from '../useGroups'

const route = useRoute()
const router = useRouter()
const store = useGroups()
const toast = useToast()

const code = computed(() => String(route.params.code ?? ''))
const loading = shallowRef(true)
const joining = shallowRef(false)
const error = shallowRef('')
const preview = ref<InvitePreview | null>(null)

const alreadyJoined = computed(() => {
  if (!preview.value) return false
  if (preview.value.alreadyMember) return true
  return !!preview.value.projectId && !!store.group(String(preview.value.projectId))
})

watch(
  [code, () => store.groupNotice.value],
  async ([currentCode, notice], _prev, onCleanup) => {
    if (notice === 'Đang tải nhóm…') return
    const controller = new AbortController()
    onCleanup(() => controller.abort())

    loading.value = true
    error.value = ''
    preview.value = null

    try {
      const r = await store.previewInviteLink(currentCode, controller.signal)
      if (controller.signal.aborted) return
      if (!r.ok) {
        if (r.error) error.value = r.error
        return
      }
      preview.value = r.value
    } finally {
      if (!controller.signal.aborted) loading.value = false
    }
  },
  { immediate: true },
)

async function accept(): Promise<void> {
  if (joining.value || !preview.value) return
  joining.value = true
  try {
    const r = await store.acceptInviteLink(code.value)
    if (!r.ok) {
      error.value = r.error
      toast.show(r.error, 'error')
      return
    }
    const { group, alreadyMember } = r.value
    toast.show(alreadyMember ? `Bạn đã là thành viên của “${group.name}”.` : `Đã tham gia nhóm “${group.name}”.`)
    await router.replace({ name: 'team-channel', params: { groupId: group.id } })
  } finally {
    joining.value = false
  }
}
</script>

<template>
  <section class="ij-wrap" aria-label="Lời mời tham gia nhóm">
    <div v-if="loading" class="ij-card">
      <span class="ij-icon"><AppIcon name="link" :size="28" /></span>
      <h1>Đang kiểm tra liên kết mời…</h1>
      <p class="ij-desc">Vui lòng chờ trong giây lát.</p>
    </div>

    <div v-else-if="preview" class="ij-card" data-test="invite-preview">
      <GroupIcon :group="{ name: preview.name, color: preview.color, icon: null, avatarUrl: preview.avatarUrl }" :size="64" />
      <span class="ij-eyebrow">Lời mời tham gia nhóm</span>
      <h1>{{ preview.name }}</h1>
      <p v-if="preview.description" class="ij-desc">{{ preview.description }}</p>
      <p class="ij-meta">
        <span><AppIcon name="users" :size="15" /> {{ preview.memberCount }} thành viên</span>
        <span v-if="preview.expiresAt">Hết hạn {{ formatDate(preview.expiresAt) }}</span>
      </p>
      <div class="ij-actions">
        <BaseButton class="ws-btn-auto" :loading="joining" data-test="invite-accept" @click="accept">
          {{ alreadyJoined ? 'Mở nhóm' : 'Tham gia nhóm' }}
        </BaseButton>
        <BaseButton variant="secondary" class="ws-btn-auto" :disabled="joining" @click="router.push({ name: 'team' })">
          Về trang Nhóm
        </BaseButton>
      </div>
    </div>

    <div v-else class="ij-card" data-test="invite-error">
      <span class="ij-icon ij-icon--err"><AppIcon name="alert" :size="28" /></span>
      <h1>Liên kết mời không khả dụng</h1>
      <p class="ij-desc">{{ error || 'Không tìm thấy mã mời.' }}</p>
      <div class="ij-actions">
        <BaseButton variant="secondary" class="ws-btn-auto" @click="router.push({ name: 'team' })">
          Về trang Nhóm
        </BaseButton>
      </div>
    </div>
  </section>
</template>

<style scoped>
.ij-wrap {
  display: grid;
  place-items: center;
  height: 100%;
  padding: 2rem;
}

.ij-card {
  display: flex;
  flex-direction: column;
  align-items: center;
  width: min(100%, 28rem);
  padding: 2rem 1.75rem;
  border: 1px solid var(--ws-border-strong);
  border-radius: 1.25rem;
  background: var(--ws-surface);
  box-shadow: var(--ws-shadow);
  text-align: center;
}

.ij-icon {
  display: grid;
  place-items: center;
  width: 4rem;
  height: 4rem;
  margin-bottom: 1rem;
  border-radius: 1.25rem;
  background: var(--ws-accent-soft);
  color: var(--ws-accent-text);
}

.ij-icon--err {
  background: color-mix(in srgb, var(--ws-danger) 14%, transparent);
  color: var(--ws-danger);
}

.ij-eyebrow {
  margin-top: 1rem;
  color: var(--ws-text-3);
  font-size: 0.75rem;
  font-weight: 700;
  letter-spacing: 0.05em;
  text-transform: uppercase;
}

.ij-card h1 {
  margin: 0.375rem 0 0;
  font-size: 1.375rem;
}

.ij-desc {
  margin: 0.5rem 0 0;
  color: var(--ws-text-2);
  font-size: 0.9375rem;
  line-height: 1.5;
}

.ij-meta {
  display: flex;
  flex-wrap: wrap;
  justify-content: center;
  gap: 0.5rem 1rem;
  margin: 0.875rem 0 0;
  color: var(--ws-text-3);
  font-size: 0.8125rem;
}

.ij-meta span {
  display: inline-flex;
  align-items: center;
  gap: 0.375rem;
}

.ij-actions {
  display: flex;
  flex-wrap: wrap;
  justify-content: center;
  gap: 0.625rem;
  margin-top: 1.5rem;
}
</style>
