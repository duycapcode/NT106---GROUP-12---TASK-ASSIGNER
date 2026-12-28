<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { apiFetch } from '@/features/auth/services/api'
import ToggleSwitch from '../../components/ToggleSwitch.vue'
import { useToast } from '../../composables/useToast'

/* Tin nhắc hạn mỗi sáng của nhóm (mặc định tắt). Chỉ có ở nhóm trên máy chủ. */
const props = defineProps<{ groupId: string; canManage: boolean }>()
const toast = useToast()

interface Settings { deadlineDigest: boolean; digestHour: number }
const settings = ref<Settings | null>(null)
const saving = ref(false)
const onServer = computed(() => /^\d+$/.test(props.groupId))
const url = computed(() => `/projects/${props.groupId}/ai-settings`)

watch(url, async (u) => {
  settings.value = null
  if (!onServer.value) return
  try {
    const s = (await apiFetch(u)) as Settings
    if (u === url.value) settings.value = s
  } catch {
    // Máy chủ chưa có phần này hoặc không kết nối được: ẩn công tắc
  }
}, { immediate: true })

async function change(deadlineDigest: boolean): Promise<void> {
  if (!settings.value || saving.value) return
  saving.value = true
  const u = url.value
  try {
    const s = (await apiFetch(u, { method: 'PUT', body: JSON.stringify({ deadlineDigest }) })) as Settings
    if (u === url.value) settings.value = s
    toast.show('Đã lưu cài đặt nhắc hạn.')
  } catch {
    toast.show('Chưa lưu được cài đặt nhắc hạn.', 'error')
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <section v-if="settings" class="gs-card" data-test="ai-background">
    <div class="gs-row">
      <div class="gs-row__text">
        <strong>Nhắc hạn mỗi sáng</strong>
        <small>Từ {{ settings.digestHour }} giờ, Trợ lý nhóm đăng việc trễ và sắp đến hạn vào kênh công khai đầu tiên đã bật AI.</small>
      </div>
      <ToggleSwitch
        :model-value="settings.deadlineDigest" label="Nhắc hạn mỗi sáng" :disabled="!canManage || saving"
        data-test="ai-deadline-digest" @update:model-value="change($event)"
      />
    </div>
  </section>
</template>
